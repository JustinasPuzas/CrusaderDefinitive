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
        var baseline=previous!=null ? CaptureOuterBaseline(previous,buildings,read) : null;
        TeamEnclosure fallback=null;
        foreach(int radius in tier==1?new[]{24,28,32,36}:new[]{42,48,54,60}) {
            var plan=OuterFiltered(keeps,enemy,FutureResourceSites(keeps,buildings,read),read,previous,radius,true,true,candidate=>{
                if(candidate.Sites.Any(p=>ResourceFootprintNear(read,p.X,p.Y)))return false;
                candidate.LayerTowers(buildings,read,previous);
                if(previous!=null && !ValidateOuterTierPlan(candidate,previous,buildings,read,baseline))return false;
                if(previous==null && !ValidatePlannedGateOutlets(candidate,buildings,read))return false;
                return true;
            });
            if(plan==null)continue;
            int room=plan.Capacity(buildings,read,tier).Count+(tier==1?buildings.Where(b=>new[]{19,11,9,26,10,24}.Contains(b.Type) && plan.ContainsInterior(b.X,b.Y,6)).Select(b=>b.Type).Distinct().Count():0);
            if(room<1)continue;
            fallback=plan;
            if(room>=(tier==1?7:6) && plan.Sites.Count(p=>p.Mapper==113)>=4 && plan.Sites.Count(p=>p.Mapper==110)>=6)return plan;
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
        var baseline=CaptureOuterBaseline(this,buildings,read);
        var surveyBuildings=FutureResourceSites(Keeps,buildings,read);
        for(int distance=12;distance<=36;distance+=6)for(int side=0;side<4;side++) {
            var box=boundary;if(side==0)box.L-=distance;else if(side==1)box.R+=distance;else if(side==2)box.T-=distance;else box.B+=distance;
            var next=Around(Keeps,enemy,surveyBuildings,read,box,true,true,true,this);
            if(next==null || next.Sites.Any(p=>ResourceFootprintNear(read,p.X,p.Y)))continue;
            if(next.roadReserved!=null) {next.reserved.Clear();next.reserved.UnionWith(next.roadReserved);}
            next.Sites.RemoveAll(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==27 || p.TowerAccess);
            next.Sites.AddRange(Sites.Where(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==27 || p.TowerAccess));
            foreach(var site in next.Sites)next.Reserve(site.X,site.Y,3);
            if(!ValidateOuterTierPlan(next,this,buildings,read,baseline))continue;
            var newSlots=next.Capacity(buildings,read,2).Where(p=>!ContainsInterior(p.X,p.Y)).ToList();
            if(newSlots.Count>=2)return next;
        }
        return null;
    }
    private sealed class OuterTierBaseline {
        internal bool HasObservedIngress;
        internal List<Tuple<Site,bool,bool>> InnerGateOutlets=new List<Tuple<Site,bool,bool>>();
        internal Dictionary<int,int> FoodStepsBefore=new Dictionary<int,int>();
        internal Dictionary<int,int> ResourceStepsBefore=new Dictionary<int,int>();
    }
    private static readonly int[] FoodWorkplaceTypes = { 30, 32, 33, 34 };
    private static readonly int[] ResourceWorkplaceTypes = { 3, 4, 5, 20 };
    private static readonly int[] AllWorkplaceTypes = { 3, 4, 5, 20, 30, 32, 33, 34 };
    private static bool WorkplaceGroundWalkable(E.LogicDebugInfo tile,HashSet<int> openGates,HashSet<int> camps) {
        if(tile.path_connection_layer<=0 || (tile.logic_layer&(River|Sea|Cliff|0x4000|0x40000000))!=0)return false;
        if(openGates.Contains(tile.structure_layer))return true;
        return (tile.structure_layer==0 || camps.Contains(tile.structure_layer)) &&
            tile.height_layer==tile.default_height_layer && !Wall(tile);
    }
    private static HashSet<int> CollectBuildingAccessTiles(Building b,int minX,int maxX,int minY,int maxY,
        Func<int,int,E.LogicDebugInfo> tile,HashSet<int> openGates,HashSet<int> camps) {
        var access=new HashSet<int>();
        int span=b.Type==20 ? 7 : 8;
        var observedCells=new List<int>();
        bool hasObservedLinkage=false;
        for(int px=Math.Max(minX,b.X-1);px<=Math.Min(maxX,b.X+span);px++) {
            for(int py=Math.Max(minY,b.Y-1);py<=Math.Min(maxY,b.Y+span);py++) {
                var bt=tile(px,py);
                if(bt.structure_layer!=b.Id)continue;
                observedCells.Add(Key(px,py));
                if(bt.path_linkage_layer!=0)hasObservedLinkage=true;
            }
        }
        if(observedCells.Count>0) {
            foreach(int cell in observedCells) {
                int px=cell/Width,py=cell%Width;
                var bt=tile(px,py);
                foreach(int offset in Neighbours) {
                    int next=cell+offset,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-px)+Math.Abs(ny-py)!=1 || nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                    var nt=tile(nx,ny);
                    if(!WorkplaceGroundWalkable(nt,openGates,camps))continue;
                    if(Math.Abs(bt.default_height_layer-nt.default_height_layer)>16)continue;
                    // When directional doorway linkage is observed on a building footprint,
                    // require reciprocal doorway linkage rather than counting unlinked facade ground.
                    if(hasObservedLinkage) {
                        if(!GroundLink(px,py,nx,ny,bt,nt,true))continue;
                    } else if(nt.path_linkage_layer!=0) {
                        int inward=nx>px?64:nx<px?4:ny>py?1:16;
                        if((nt.path_linkage_layer&inward)==0)continue;
                    }
                    access.Add(next);
                }
            }
            return access;
        }
        int nom=b.Type==20 ? 6 : b.Type==10 ? 2 : b.Type==19 ? 4 : 3;
        int x0=b.X,x1=b.X+nom-1,y0=b.Y,y1=b.Y+nom-1;
        for(int px=Math.Max(minX,x0);px<=Math.Min(maxX,x1);px++) {
            for(int py=Math.Max(minY,y0);py<=Math.Min(maxY,y1);py++) {
                var bt=tile(px,py);
                foreach(int offset in Neighbours) {
                    int next=Key(px,py)+offset,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-px)+Math.Abs(ny-py)!=1 || nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                    if(nx>=x0 && nx<=x1 && ny>=y0 && ny<=y1)continue;
                    var nt=tile(nx,ny);
                    if(!WorkplaceGroundWalkable(nt,openGates,camps))continue;
                    if(Math.Abs(bt.default_height_layer-nt.default_height_layer)>16)continue;
                    access.Add(next);
                }
            }
        }
        return access;
    }
    private static Dictionary<int,int> MeasureWorkplaceSteps(List<Building> keeps,IList<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read,int hubType,int[] workplaceTypes,Bounds scope) {
        var result=new Dictionary<int,int>();
        var owners=new HashSet<int>(keeps.Select(k=>k.Owner));
        var allHubs=buildings.Where(b=>owners.Contains(b.Owner) && b.Type==hubType).ToList();
        var allWorkplaces=buildings.Where(b=>owners.Contains(b.Owner) && workplaceTypes.Contains(b.Type) && b.Id>0).ToList();
        if(allHubs.Count==0 || allWorkplaces.Count==0)return result;
        int minX=Math.Max(1,Math.Min(scope.L,Math.Min(allHubs.Min(b=>b.X),allWorkplaces.Min(b=>b.X)))-40);
        int maxX=Math.Min(Width-2,Math.Max(scope.R,Math.Max(allHubs.Max(b=>b.X),allWorkplaces.Max(b=>b.X)))+40);
        int minY=Math.Max(1,Math.Min(scope.T,Math.Min(allHubs.Min(b=>b.Y),allWorkplaces.Min(b=>b.Y)))-40);
        int maxY=Math.Min(Width-2,Math.Max(scope.B,Math.Max(allHubs.Max(b=>b.Y),allWorkplaces.Max(b=>b.Y)))+40);
        var openGates=new HashSet<int>(buildings.Where(b=>owners.Contains(b.Owner) && Gate(b.Type)).Select(b=>b.Id));
        var camps=new HashSet<int>(buildings.Where(b=>owners.Contains(b.Owner) && b.Type==55).Select(b=>b.Id));
        var cache=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> tile=(x,y)=>{
            int k=Key(x,y);E.LogicDebugInfo v;
            if(!cache.TryGetValue(k,out v)) {v=read(x,y);cache.Add(k,v);}
            return v;
        };
        // Workers deliver only to their own seat's granaries/stockpiles, never an ally's hub.
        foreach(int owner in owners.OrderBy(o=>o)) {
            var hubs=allHubs.Where(b=>b.Owner==owner).ToList();
            var workplaces=allWorkplaces.Where(b=>b.Owner==owner).ToList();
            if(hubs.Count==0 || workplaces.Count==0)continue;
            var dist=new Dictionary<int,int>();
            var queue=new Queue<int>();
            foreach(var hub in hubs) {
                foreach(int cell in CollectBuildingAccessTiles(hub,minX,maxX,minY,maxY,tile,openGates,camps)) {
                    if(!dist.ContainsKey(cell)) {dist.Add(cell,0);queue.Enqueue(cell);}
                }
            }
            while(queue.Count>0 && dist.Count<120000) {
                int cell=queue.Dequeue(),steps=dist[cell],cx=cell/Width,cy=cell%Width;
                var cur=tile(cx,cy);
                foreach(int offset in Neighbours) {
                    int next=cell+offset,nx=next/Width,ny=next%Width;
                    if(Math.Abs(nx-cx)+Math.Abs(ny-cy)!=1 || nx<minX || nx>maxX || ny<minY || ny>maxY || dist.ContainsKey(next))continue;
                    var to=tile(nx,ny);
                    if(!WorkplaceGroundWalkable(to,openGates,camps) || !StepLinked(cx,cy,nx,ny,cur,to))continue;
                    dist.Add(next,steps+1);queue.Enqueue(next);
                }
            }
            foreach(var wp in workplaces) {
                int best=int.MaxValue;
                foreach(int cell in CollectBuildingAccessTiles(wp,minX,maxX,minY,maxY,tile,openGates,camps)) {
                    int d;
                    if(dist.TryGetValue(cell,out d) && d<best)best=d;
                }
                if(best<int.MaxValue)result[wp.Id]=best;
            }
        }
        return result;
    }
    private static OuterTierBaseline CaptureOuterBaseline(TeamEnclosure previous,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var baseline=new OuterTierBaseline();
        var preSurvey=previous.SurveyGroundRoutes(buildings,read);
        baseline.HasObservedIngress=preSurvey.AllKeepsConnected;
        foreach(var ig in previous.Sites.Where(p=>GateMapper(p.Mapper))) {
            int dx,dy;previous.GateDirection(ig,out dx,out dy);
            bool neg=preSurvey.Cells.Contains(Key(ig.X-7*dx,ig.Y-7*dy));
            bool pos=preSurvey.Cells.Contains(Key(ig.X+7*dx,ig.Y+7*dy));
            baseline.InnerGateOutlets.Add(Tuple.Create(ig,neg,pos));
        }
        baseline.FoodStepsBefore=MeasureWorkplaceSteps(previous.Keeps,buildings,read,19,FoodWorkplaceTypes,previous.boundary);
        baseline.ResourceStepsBefore=MeasureWorkplaceSteps(previous.Keeps,buildings,read,10,ResourceWorkplaceTypes,previous.boundary);
        return baseline;
    }
    private static void BuildVirtualPlanOverlay(TeamEnclosure plan,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,
        out List<Building> virtualBuildings,out Func<int,int,E.LogicDebugInfo> virtualRead) {
        virtualBuildings=new List<Building>(buildings);
        var wallCells=new HashSet<int>();
        var gateCells=new Dictionary<int,Tuple<int,bool,bool>>();
        var existingGates=buildings.Where(b=>plan.Keeps.Any(k=>k.Owner==b.Owner) && Gate(b.Type)).ToList();
        int owner=plan.Keeps[0].Owner;
        int nextVirtualId=-5000;
        foreach(var gs in plan.Sites.Where(p=>GateMapper(p.Mapper))) {
            var standing=existingGates.FirstOrDefault(b=>Distance(b.X+2,b.Y+2,gs.X,gs.Y)<=3 || Distance(b.X,b.Y,gs.X,gs.Y)<=3);
            if(standing!=null)continue;
            int id=nextVirtualId--;
            virtualBuildings.Add(new Building{Id=id,Owner=owner,Type=46,X=gs.X-2,Y=gs.Y-2});
            bool ew=gs.Mapper==145;
            for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++) {
                bool passage=ew ? dy==0 : dx==0;
                gateCells[Key(gs.X+dx,gs.Y+dy)]=Tuple.Create(id,passage,ew);
            }
        }
        foreach(var ws in plan.Sites.Where(p=>p.Mapper==25)) {
            int k=Key(ws.X,ws.Y);
            if(!gateCells.ContainsKey(k))wallCells.Add(k);
        }
        foreach(var st in plan.Sites.Where(p=>p.Mapper==27)) {
            int sx=Math.Sign(st.EndX-st.X),sy=Math.Sign(st.EndY-st.Y);
            int len=Math.Max(Math.Abs(st.EndX-st.X),Math.Abs(st.EndY-st.Y));
            for(int i=0;i<=len;i++) {
                int px=st.X+i*sx,py=st.Y+i*sy;
                if(!GameWorld.ContainsCoordinate(px,py))continue;
                int k=Key(px,py);
                if(!gateCells.ContainsKey(k))wallCells.Add(k);
            }
        }
        foreach(var ts in plan.Sites.Where(p=>p.Mapper==110 || p.Mapper==113)) {
            int r=ts.Mapper==113 ? 3 : 2;
            for(int dx=-r;dx<=r;dx++)for(int dy=-r;dy<=r;dy++) {
                int px=ts.X+dx,py=ts.Y+dy;
                if(!GameWorld.ContainsCoordinate(px,py))continue;
                int k=Key(px,py);
                if(!gateCells.ContainsKey(k))wallCells.Add(k);
            }
        }
        var cache=new Dictionary<int,E.LogicDebugInfo>();
        virtualRead=(x,y)=>{
            int k=Key(x,y);E.LogicDebugInfo v;
            if(cache.TryGetValue(k,out v))return v;
            var raw=read(x,y);
            Tuple<int,bool,bool> vg;
            if(gateCells.TryGetValue(k,out vg)) {
                var t=raw;
                t.height_layer=raw.default_height_layer+90;
                t.wall_gfx_layer=1;
                if(vg.Item2) {
                    // Model only the gate's actual centerline passage as traversable along its pass-through axis.
                    t.structure_layer=vg.Item1;
                    if(t.path_linkage_layer!=0)t.path_linkage_layer&=vg.Item3 ? (4 | 64) : (1 | 16);
                } else {
                    // Solid gate flanks are impassable masonry; never expose them as open gate structure tiles.
                    t.structure_layer=0;
                    t.path_connection_layer=0;
                    t.path_linkage_layer=0;
                    t.wall_owner_layer=owner-1;
                }
                cache[k]=t;return t;
            }
            if(wallCells.Contains(k) && raw.structure_layer==0 && !NaturalBarrier(raw)) {
                var t=raw;
                t.height_layer=raw.default_height_layer+90;
                t.wall_gfx_layer=1;
                t.wall_owner_layer=owner-1;
                t.path_connection_layer=0;
                t.path_linkage_layer=0;
                cache[k]=t;return t;
            }
            cache[k]=raw;return raw;
        };
    }
    private static bool ValidatePlannedGateOutlets(TeamEnclosure plan,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var preSurvey=plan.SurveyGroundRoutes(buildings,read);
        if(!preSurvey.AllKeepsConnected)return true;
        List<Building> virtualBuildings;Func<int,int,E.LogicDebugInfo> virtualRead;
        BuildVirtualPlanOverlay(plan,buildings,read,out virtualBuildings,out virtualRead);
        var postSurvey=plan.SurveyGroundRoutes(virtualBuildings,virtualRead);
        if(!postSurvey.AllKeepsConnected)return false;
        foreach(var og in plan.Sites.Where(p=>GateMapper(p.Mapper))) {
            int dx,dy;plan.GateDirection(og,out dx,out dy);
            if(!postSurvey.Cells.Contains(Key(og.X-7*dx,og.Y-7*dy)) || !postSurvey.Cells.Contains(Key(og.X+7*dx,og.Y+7*dy)))
                return false;
        }
        return true;
    }
    private sealed class BypassBaseline {
        internal bool HasObservedIngress;
        internal List<Tuple<TeamEnclosure,OuterTierBaseline>> InnerBaselines=new List<Tuple<TeamEnclosure,OuterTierBaseline>>();
        internal Dictionary<int,int> FoodStepsBefore=new Dictionary<int,int>();
        internal Dictionary<int,int> ResourceStepsBefore=new Dictionary<int,int>();
    }
    private BypassBaseline CaptureBypassBaseline(List<TeamEnclosure> innerRings,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        var b=new BypassBaseline();
        var preSurvey=SurveyGroundRoutes(buildings,read);
        b.HasObservedIngress=preSurvey.AllKeepsConnected;
        foreach(var ring in innerRings) {
            if(ring!=null)b.InnerBaselines.Add(Tuple.Create(ring,CaptureOuterBaseline(ring,buildings,read)));
        }
        b.FoodStepsBefore=MeasureWorkplaceSteps(Keeps,buildings,read,19,FoodWorkplaceTypes,boundary);
        b.ResourceStepsBefore=MeasureWorkplaceSteps(Keeps,buildings,read,10,ResourceWorkplaceTypes,boundary);
        return b;
    }
    private static bool SiteBlocksInnerOutlet(TeamEnclosure ring,Site site) {
        if(ring==null)return false;
        if(site.Mapper==27) {
            int sx=Math.Sign(site.EndX-site.X),sy=Math.Sign(site.EndY-site.Y);
            int len=Math.Max(Math.Abs(site.EndX-site.X),Math.Abs(site.EndY-site.Y));
            for(int i=0;i<=len;i++)if(ring.BlocksGateOutlet(site.X+i*sx,site.Y+i*sy,true))return true;
            return false;
        }
        return ring.BlocksGateOutlet(site.X,site.Y,site.TowerAccess);
    }
    private static bool SiteOverlapsStandingFarm(Site site,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        if(site.Mapper==27) {
            int sx=Math.Sign(site.EndX-site.X),sy=Math.Sign(site.EndY-site.Y);
            int len=Math.Max(Math.Abs(site.EndX-site.X),Math.Abs(site.EndY-site.Y));
            for(int i=0;i<=len;i++) {
                int px=site.X+i*sx,py=site.Y+i*sy;
                if(GameWorld.ContainsCoordinate(px,py) &&
                    ((read(px,py).logic_layer&FarmPlotFlag)!=0 || OnStandingFarmFootprint(buildings,px,py)))
                    return true;
            }
            return false;
        }
        int r=site.Mapper==113 ? 3 : (site.Mapper==110 || GateMapper(site.Mapper)) ? 2 : 0;
        for(int dx=-r;dx<=r;dx++)for(int dy=-r;dy<=r;dy++) {
            int px=site.X+dx,py=site.Y+dy;
            if(GameWorld.ContainsCoordinate(px,py) &&
                ((read(px,py).logic_layer&FarmPlotFlag)!=0 || OnStandingFarmFootprint(buildings,px,py)))
                return true;
        }
        return false;
    }
    private bool ValidateBypassResult(List<TeamEnclosure> innerRings,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,BypassBaseline baseline) {
        foreach(var ring in innerRings) {
            if(ring==null)continue;
            foreach(var site in Sites.Where(p=>p.Mapper==25 || p.Mapper==110 || p.Mapper==113 || p.Mapper==27))
                if(SiteBlocksInnerOutlet(ring,site))return false;
        }
        if(!baseline.HasObservedIngress && baseline.FoodStepsBefore.Count==0 && baseline.ResourceStepsBefore.Count==0 &&
            baseline.InnerBaselines.All(ib=>!ib.Item2.HasObservedIngress))
            return true;
        List<Building> virtualBuildings;Func<int,int,E.LogicDebugInfo> virtualRead;
        BuildVirtualPlanOverlay(this,buildings,read,out virtualBuildings,out virtualRead);
        if(baseline.HasObservedIngress) {
            var postOuter=SurveyGroundRoutes(virtualBuildings,virtualRead);
            if(!postOuter.AllKeepsConnected)return false;
            foreach(var og in Sites.Where(p=>GateMapper(p.Mapper))) {
                int dx,dy;GateDirection(og,out dx,out dy);
                if(!postOuter.Cells.Contains(Key(og.X-7*dx,og.Y-7*dy)) || !postOuter.Cells.Contains(Key(og.X+7*dx,og.Y+7*dy)))
                    return false;
            }
        }
        foreach(var ib in baseline.InnerBaselines) {
            if(!ib.Item2.HasObservedIngress)continue;
            var postInner=ib.Item1.SurveyGroundRoutes(virtualBuildings,virtualRead);
            if(!postInner.AllKeepsConnected)return false;
            foreach(var entry in ib.Item2.InnerGateOutlets) {
                var ig=entry.Item1;int dx,dy;ib.Item1.GateDirection(ig,out dx,out dy);
                if(entry.Item2 && !postInner.Cells.Contains(Key(ig.X-7*dx,ig.Y-7*dy)))return false;
                if(entry.Item3 && !postInner.Cells.Contains(Key(ig.X+7*dx,ig.Y+7*dy)))return false;
            }
        }
        if(baseline.FoodStepsBefore.Count>0) {
            var afterFood=MeasureWorkplaceSteps(Keeps,virtualBuildings,virtualRead,19,FoodWorkplaceTypes,boundary);
            foreach(var kv in baseline.FoodStepsBefore) {
                int after;
                if(!afterFood.TryGetValue(kv.Key,out after))return false;
                int before=kv.Value;
                int maxSteps=before<180 ? Math.Min(240,before+Math.Max(48,before/2)) : before+48;
                if(after>maxSteps)return false;
            }
        }
        if(baseline.ResourceStepsBefore.Count>0) {
            var afterRes=MeasureWorkplaceSteps(Keeps,virtualBuildings,virtualRead,10,ResourceWorkplaceTypes,boundary);
            foreach(var kv in baseline.ResourceStepsBefore) {
                int after;
                if(!afterRes.TryGetValue(kv.Key,out after))return false;
                int before=kv.Value;
                if(after>before+Math.Max(64,before/2))return false;
            }
        }
        return true;
    }
    private static bool ValidateOuterTierPlan(TeamEnclosure plan,TeamEnclosure previous,IList<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read,OuterTierBaseline baseline) {
        foreach(var site in plan.Sites.Where(p=>p.Mapper==25 || p.Mapper==110 || p.Mapper==113 || p.Mapper==27)) {
            if(SiteBlocksInnerOutlet(previous,site))return false;
        }
        foreach(var site in plan.Sites) {
            if(SiteOverlapsStandingFarm(site,buildings,read))return false;
        }
        List<Building> virtualBuildings;Func<int,int,E.LogicDebugInfo> virtualRead;
        BuildVirtualPlanOverlay(plan,buildings,read,out virtualBuildings,out virtualRead);
        if(baseline!=null && baseline.HasObservedIngress) {
            var postOuter=plan.SurveyGroundRoutes(virtualBuildings,virtualRead);
            if(!postOuter.AllKeepsConnected)return false;
            foreach(var og in plan.Sites.Where(p=>GateMapper(p.Mapper))) {
                int dx,dy;plan.GateDirection(og,out dx,out dy);
                if(!postOuter.Cells.Contains(Key(og.X-7*dx,og.Y-7*dy)) || !postOuter.Cells.Contains(Key(og.X+7*dx,og.Y+7*dy)))
                    return false;
            }
            var postInner=previous.SurveyGroundRoutes(virtualBuildings,virtualRead);
            if(!postInner.AllKeepsConnected)return false;
            foreach(var entry in baseline.InnerGateOutlets) {
                var ig=entry.Item1;int dx,dy;previous.GateDirection(ig,out dx,out dy);
                if(entry.Item2 && !postInner.Cells.Contains(Key(ig.X-7*dx,ig.Y-7*dy)))return false;
                if(entry.Item3 && !postInner.Cells.Contains(Key(ig.X+7*dx,ig.Y+7*dy)))return false;
            }
        }
        if(baseline!=null && baseline.FoodStepsBefore.Count>0) {
            var afterFood=MeasureWorkplaceSteps(plan.Keeps,virtualBuildings,virtualRead,19,FoodWorkplaceTypes,plan.boundary);
            foreach(var kv in baseline.FoodStepsBefore) {
                int after;
                if(!afterFood.TryGetValue(kv.Key,out after))return false;
                int before=kv.Value;
                int maxSteps=before<180 ? Math.Min(240,before+Math.Max(48,before/2)) : before+48;
                if(after>maxSteps)return false;
            }
        }
        if(baseline!=null && baseline.ResourceStepsBefore.Count>0) {
            var afterRes=MeasureWorkplaceSteps(plan.Keeps,virtualBuildings,virtualRead,10,ResourceWorkplaceTypes,plan.boundary);
            foreach(var kv in baseline.ResourceStepsBefore) {
                int after;
                if(!afterRes.TryGetValue(kv.Key,out after))return false;
                int before=kv.Value;
                if(after>before+Math.Max(64,before/2))return false;
            }
        }
        return true;
    }
    private void LayerTowers(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,TeamEnclosure previous=null) {
        if(roadReserved!=null) {reserved.Clear();reserved.UnionWith(roadReserved);}
        Sites.RemoveAll(p=>p.Mapper==110 || p.Mapper==113 || p.Mapper==27 || p.TowerAccess);
        var survey=new Survey(read,buildings,Keeps);var b=boundary;
        var walls=Sites.Where(p=>p.Mapper==25).ToList();Sites.RemoveAll(p=>p.Mapper==25);
        var workplaces=buildings.Where(p=>survey.Owners.Contains(p.Owner) && AllWorkplaceTypes.Contains(p.Type)).ToList();
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper)).ToArray()) {
            int oldX=gate.X,oldY=gate.Y;
            int nx=gate.X==b.L?-1:gate.X==b.R?1:0,ny=gate.Y==b.T?-1:gate.Y==b.B?1:0;
            // Outer-tier gates are positioned for inner-gate pass-through alignment and verified
            // plateau/orchard routes; never yank them to wall midpoints or valley traps.
            if(previous==null && !survey.Forts.Values.Any(f=>Gate(f.Type) && Distance(f.X+2,f.Y+2,gate.X,gate.Y)<=3)) {
                int x=gate.Mapper==145?gate.X:(b.L+b.R)/2,y=gate.Mapper==145?(b.T+b.B)/2:gate.Y;
                int side=GateSide(b,x,y);
                bool hasSideWorkplaces=workplaces.Any(p=>side==0?p.X<b.L:side==1?p.X>b.R:side==2?p.Y<b.T:p.Y>b.B);
                bool clear=!hasSideWorkplaces && Sites.All(g=>g==gate || !GateMapper(g.Mapper) || Distance(g.X,g.Y,x,y)>=16) &&
                    GateSiteValid(b,survey,x,y,true);
                for(int n=4;clear && n<=10;n++)if(!survey.Open(x+n*nx,y+n*ny))clear=false;
                if(clear && Approaches(b,survey,Key(x-3*nx,y-3*ny),new HashSet<int>(),true)) {
                    gate.X=x;gate.Y=y;
                    if(oldX!=x || oldY!=y) {
                        walls.RemoveAll(w=>w.X==x && w.Y==y);
                        if(!NaturalBarrier(survey.Tile(oldX,oldY)))walls.Add(new Site{X=oldX,Y=oldY,Mapper=25});
                    }
                }
            }
            for(int n=-12;n<=12;n++) {
                int rx=gate.X+n*nx,ry=gate.Y+n*ny;
                if(n<-7) {
                    if(Keeps.Any(k=>Distance(rx,ry,k.X+3,k.Y+3)<=12))continue;
                    Reserve(rx,ry,1);
                    continue;
                }
                Reserve(rx,ry,3);
            }
        }
        // Gate exits remain independent roads; small sites may retain one useful exit.
        foreach(var gate in Sites.Where(p=>GateMapper(p.Mapper)).ToArray()) {
            bool vertical=gate.Mapper==145;
            foreach(int side in new[]{-1,1})foreach(int distance in new[]{10,13,16}) {
                int x=gate.X+(vertical?0:side*distance),y=gate.Y+(vertical?side*distance:0);
                if(AddLayerTower(x,y,110,survey,previous))break;
            }
        }
        for(int side=0;side<4;side++) {
            if(Sites.Any(p=>GateMapper(p.Mapper) && GateSide(b,p.X,p.Y)==side))continue;
            int x=side==0?b.L:side==1?b.R:(b.L+b.R)/2;
            int y=side==2?b.T:side==3?b.B:(b.T+b.B)/2;
            foreach(int offset in new[]{0,-4,4,-8,8})if(AddLayerTower(x+(side<2?0:offset),y+(side<2?offset:0),110,survey,previous))break;
        }
        foreach(int sx in new[]{-1,1})foreach(int sy in new[]{-1,1})foreach(int inset in new[]{6,10,14}) {
            int x=sx<0?b.L+inset:b.R-inset,y=sy<0?b.T+inset:b.B-inset;
            if(AddLayerTower(x,y,113,survey,previous))break;
        }
        Sites.AddRange(walls.Where(w=>!Sites.Any(p=>p.X==w.X && p.Y==w.Y && (p.Mapper==25 || GateMapper(p.Mapper)))));
        foreach(var site in Sites)Reserve(site.X,site.Y,3);
    }
    public bool AddSurplusLookout(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,
        IEnumerable<CapacitySite> reservedCapacity=null,IEnumerable<TeamEnclosure> innerRings=null) {
        var survey=new Survey(read,buildings,Keeps);var routes=GroundRoutes(buildings,read);
        var rings=innerRings==null ? new List<TeamEnclosure>() : innerRings.Where(r=>r!=null).ToList();
        var baseline=CaptureBypassBaseline(rings,buildings,read);
        var walls=Sites.Where(p=>p.Mapper==25 && !p.TowerAccess).ToList();
        var wallSet=new HashSet<Site>(walls);
        Func<bool> validate=()=>ValidateBypassResult(rings,buildings,read,baseline);
        foreach(var wall in walls.OrderByDescending(w=>Sites.Where(p=>p.Mapper==110 || p.Mapper==113).Select(p=>Distance(p.X,p.Y,w.X,w.Y)).DefaultIfEmpty(999).Min())) {
            int dx=wall.X==boundary.L?1:wall.X==boundary.R?-1:0,dy=wall.Y==boundary.T?1:wall.Y==boundary.B?-1:0;
            if(Math.Abs(dx)+Math.Abs(dy)!=1)continue;
            int x=wall.X+6*dx,y=wall.Y+6*dy;
            if((reservedCapacity ?? Enumerable.Empty<CapacitySite>()).Any(p=>Distance(p.X+2,p.Y+2,x,y)<9) || Sites.Any(p=>(p.Mapper==110 || p.Mapper==113) && Distance(p.X,p.Y,x,y)<18) || !routes.Contains(Key(x,y)))continue;
            Sites.RemoveAll(p=>wallSet.Contains(p));
            bool added=AddLayerTower(x,y,110,survey,null,rings,validate,walls);
            Sites.AddRange(walls);
            if(added)return true;
        }
        return false;
    }
    private static bool GateMapper(int mapper) {return mapper==144 || mapper==145;}
    private bool AddLayerTower(int x,int y,int mapper,Survey survey,TeamEnclosure previous=null,
        IEnumerable<TeamEnclosure> innerRings=null,Func<bool> validate=null,List<Site> deferredWalls=null) {
        if(mapper==110) {x+=x==boundary.L?-3:x==boundary.R?3:0;y+=y==boundary.T?-3:y==boundary.B?3:0;}
        int radius=mapper==113?3:2;
        if(ResourceFootprintNear(survey.Tile,x,y) || !survey.Footprint(x,y,radius) || Sites.Any(p=>Distance(p.X,p.Y,x,y)<(GateMapper(p.Mapper)?9:8)))return false;
        Func<int,int,bool> blocksInner=(px,py)=>
            previous!=null && previous.BlocksGateOutlet(px,py,true) ||
            innerRings!=null && innerRings.Any(r=>r!=null && r.BlocksGateOutlet(px,py,true));
        if(previous!=null || innerRings!=null) {
            for(int dx=-radius;dx<=radius;dx++)for(int dy=-radius;dy<=radius;dy++)
                if(blocksInner(x+dx,y+dy))return false;
        }
        var deferredSet=deferredWalls==null ? null : new HashSet<Site>(deferredWalls);
        var post=new Site{X=x,Y=y,Mapper=mapper};Sites.Add(post);
        foreach(int direction in Neighbours) {
            int dx=Math.Abs(direction)==Width?Math.Sign(direction):0,dy=dx==0?direction:0;
            int edge=mapper==113?(dx<0 || dy<0?4:3):2;
            bool clear=true;
            for(int i=edge;i<=edge+7;i++) {
                int px=x+i*dx,py=y+i*dy;
                if(!ContainsInterior(px,py,-1) || !survey.Open(px,py) || Sites.Any(p=>p!=post && Distance(p.X,p.Y,px,py)<4) ||
                    blocksInner(px,py)) {clear=false;break;}
            }
            if(!clear)continue;
            var accessWall=new Site{X=x+edge*dx,Y=y+edge*dy,Mapper=25,TowerAccess=true,ForTower=post};
            var stair=new Site{X=x+(edge+1)*dx,Y=y+(edge+1)*dy,EndX=x+(edge+6)*dx,EndY=y+(edge+6)*dy,Mapper=27,ForTower=post};
            Sites.Add(accessWall);
            Sites.Add(stair);
            if(validate!=null) {
                if(deferredWalls!=null)Sites.AddRange(deferredWalls);
                bool ok=validate();
                if(deferredSet!=null)Sites.RemoveAll(p=>deferredSet.Contains(p));
                if(!ok) {
                    Sites.Remove(accessWall);
                    Sites.Remove(stair);
                    continue;
                }
            }
            Reserve(x,y,radius);
            for(int i=edge;i<=edge+7;i++)Reserve(x+i*dx,y+i*dy,1);
            return true;
        }
        Sites.Remove(post);return false;
    }
    public List<CapacitySite> Capacity(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,int tier) {
        var result=new List<CapacitySite>();
        HashSet<int> stockpileReserve=null;
        if(tier==1) {
            stockpileReserve=new HashSet<int>();
            foreach(int owner in Keeps.Select(k=>k.Owner).Distinct().OrderBy(o=>o)) {
                var ownerPiles=buildings.Where(b=>b.Owner==owner && b.Type==CastleServicePolicy.StockpileType).ToList();
                if(ownerPiles.Count==0)continue;
                var ownerKeep=Keeps.FirstOrDefault(k=>k.Owner==owner);
                Func<int,int,bool> regionOk=(px,py)=>ContainsInterior(px,py,3) &&
                    (ownerKeep==null || !buildings.Any(other=>other.Owner!=owner && other.Type>=40 && other.Type<=44 &&
                        Distance(other.X,other.Y,px,py)<Distance(ownerKeep.X,ownerKeep.Y,px,py)));
                stockpileReserve.UnionWith(CastleServicePolicy.ReservedStockpileExpansionTiles(
                    ownerPiles,read,(px,py)=>Reserved(px,py),regionOk));
            }
        }
        var standingFarms=buildings.Where(b=>b.Id>0 && FarmPlotWidth(b.Type)>0).ToList();
        // Six-tile footprints, a full traversable tile between footprints, and
        // an extra aisle between each pair of columns / three rows.
        string[] core={"granary","armoury","barracks","market","stockpile","engineers"};
        for(int x=boundary.L+7;x+6<boundary.R-5;x+=8)for(int y=boundary.T+7;y+6<boundary.B-5;y+=8) {
            if(tier==2 && Keeps.Any(k=>Distance(x,y,k.X,k.Y)<25))continue;
            if(ResourceFootprintNear(read,x,y,9))continue;
            bool clear=true;
            for(int dx=-3;dx<=3 && clear;dx++)for(int dy=-3;dy<=3;dy++) {
                var t=read(x+dx,y+dy);
                if(Reserved(x+dx,y+dy) || stockpileReserve!=null && stockpileReserve.Contains(Key(x+dx,y+dy)) || t.path_connection_layer<=0 || t.structure_layer!=0 || Wall(t) || t.town_iron>0 || t.town_stone_value>0 || t.town_oasis>0 || (t.logic_layer&(0x1000|FarmPlotFlag))!=0 || standingFarms.Count>0 && OnStandingFarmFootprint(standingFarms,x+dx,y+dy)) {clear=false;break;}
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
        return SurveyGroundRoutes(buildings,read,closedGates,12,0);
    }
    public GroundRouteSurvey SurveyGroundRoutes(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates,int margin) {
        return SurveyGroundRoutes(buildings,read,closedGates,margin,0);
    }
    public GroundRouteSurvey SurveyGroundRoutes(IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read,IEnumerable<int> closedGates,int margin,int requiredKeepId) {
        int pad=Math.Max(12,margin);
        var result=new GroundRouteSurvey();
        var closed=new HashSet<int>(closedGates ?? Enumerable.Empty<int>());
        // Gate passages bridge native components. A keep roof is a separate
        // surface, so neither its identity nor a positive connection is a seed.
        var gates=new HashSet<int>(buildings.Where(b=>Keeps.Any(k=>k.Owner==b.Owner) && Gate(b.Type) && !closed.Contains(b.Id)).Select(b=>b.Id));
        // The native peasant campground (55) can occupy the ground doorstep.
        // Its observed ground/path fields are required, not a generic building whitelist.
        var camps=new HashSet<int>(buildings.Where(b=>b.Type==55 && Keeps.Any(k=>k.Owner==b.Owner && Distance(b.X,b.Y,k.X+3,k.Y+3)<=12)).Select(b=>b.Id));
        Func<int,int,bool> walk=(x,y)=>{
            if(x<boundary.L-pad || x>boundary.R+pad || y<boundary.T-pad || y>boundary.B+pad || !GameWorld.ContainsCoordinate(x,y))return false;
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
        // at physical keep ingress; when requiredKeepId > 0, restrict selection
        // to components rooted at that acting keep instead of an ally-only component.
        var examined=new HashSet<int>();int bestKeeps=-1,bestInterior=-1;
        foreach(var seed in result.Seeds) {
            if(requiredKeepId>0 && seed.KeepId!=requiredKeepId)continue;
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
            if(requiredKeepId>0 && !result.Seeds.Any(s=>s.KeepId==requiredKeepId && reached.Contains(Key(s.X,s.Y))))continue;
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
