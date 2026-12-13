using System;
using System.Collections.Generic;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;
public sealed unsafe partial class Captain {
    private Func<int,int,E.LogicDebugInfo> layerTerrain=Terrain;
    private readonly HashSet<string> layerObservedSites=new HashSet<string>();
    private static string LayerSiteKey(Site site) {return site.Mapper+":"+site.X+":"+site.Y;}
    private void ObserveLayerSite(Site site) {if(frontierName!=null)layerObservedSites.Add(LayerSiteKey(site));}
    private readonly Dictionary<TeamEnclosure,List<Site>> layerRepairSites=new Dictionary<TeamEnclosure,List<Site>>();
    private int nextLayerSurvey,nextLayerStaff,nextLayerExtra;
    private string layerFailure;
    private readonly Dictionary<TeamEnclosure,List<TeamEnclosure.CapacitySite>> layerCapacity=new Dictionary<TeamEnclosure,List<TeamEnclosure.CapacitySite>>();
    private readonly List<object> castleLayerChanges=new List<object>();
    private static readonly string[] LayerCore={"granary","armoury","barracks","market","stockpile","engineers"};
    private static bool LayerManufacturing(string name) {return new[]{"fletcher","armourer","tanner","mill","bakery"}.Contains(name);}
    public int CastleLayerTier {get {return frontierName==null?0:ringStage;}}
    public string CastleLayerReason {get {return layerFailure;}}
    private int LayerMoatDistance {get {return frontierName!=null && InnerLayer!=null?9:6;}}
    private TeamEnclosure InnerLayer {get {return previousPerimeters.Count>0?previousPerimeters[0]:shared;}}
    private void LayerStatus(int tick,string reason) {
        if(reason==layerFailure)return;layerFailure=reason;Log(tick,"Castle layers: "+reason);
        if(recordMatch)castleLayerChanges.Add(new{tick,seat,tier=ringStage,purpose=ringStage<=1?"keep":"manufacturing",reason});
    }
    private List<TeamEnclosure.CapacitySite> LayerSlots(TeamEnclosure plan,List<Building> buildings,int tier) {
        List<TeamEnclosure.CapacitySite> slots;
        if(!layerCapacity.TryGetValue(plan,out slots)) {
            slots=plan.Capacity(buildings,layerTerrain,tier);
            if(tier==1) {
                var free=slots.ToList();slots=new List<TeamEnclosure.CapacitySite>();
                foreach(string purpose in LayerCore) {
                    int type=(int)BuildOption.Find(purpose).Structure;
                    var existing=buildings.FirstOrDefault(b=>b.Owner==seat && b.Type==type && plan.ContainsInterior(b.X,b.Y,4));
                    if(existing!=null)slots.Add(new TeamEnclosure.CapacitySite{Purpose=purpose,X=existing.X,Y=existing.Y,Size=6});
                    else if(free.Count>0) {var pad=free[0];free.RemoveAt(0);pad.Purpose=purpose;slots.Add(pad);}
                }
                foreach(var spare in free.Take(2)) {spare.Purpose="core reserve";slots.Add(spare);}
            }
            layerCapacity[plan]=slots;
        }
        return slots;
    }
    private void EnsureCastleLayers(int tick,List<Building> buildings) {
        if(frontierName==null || shared!=null || tick<nextLayerSurvey)return;
        nextLayerSurvey=tick+2400;
        var keeps=buildings.Where(b=>IsKeep(b.Type) && frontierBuilders.Contains(b.Owner));
        var group=TeamEnclosure.Cluster(home,keeps,sharedDistance>0?sharedDistance:64);
        if(group.Count>1 && seat!=group.Min(k=>k.Owner))return;
        var plan=FrontierWallPlan(group,enemy,buildings,null,24,1);
        if(plan==null) {LayerStatus(tick,"no safe keep-capacity enclosure fits; retaining early firing front");return;}
        firstCurtain=curtain;shared=plan;reservedOuter=null;ringStage=1;enclosed=false;
        curtain=CurtainWork().Select(LocalSite).ToList();LayerSlots(plan,buildings,1);
        LayerStatus(tick,"keep blueprint: "+plan.Sites.Count(p=>p.Mapper==LookoutTowerMapper)+" lookouts, "+plan.Sites.Count(p=>p.Mapper==SquareTowerMapper)+" large towers; physical completion pending");
    }
    private IEnumerable<Site> LayerRepairWork() {
        foreach(var ring in previousPerimeters) {
            List<Site> work;if(!layerRepairSites.TryGetValue(ring,out work)) {work=ring.WorkFor(seat,frontierBuilders).Select(LocalSite).ToList();layerRepairSites[ring]=work;}
            foreach(var site in work)yield return site;
        }
    }
    private bool LayerRepairSite(Site site) {return layerObservedSites.Contains(LayerSiteKey(site));}
    private bool NeedsLayerRepair(List<Building> buildings) {return frontierName!=null && (previousPerimeters.Any(p=>!p.LayerSealed(buildings,Terrain)) || shared!=null && !shared.LayerSealed(buildings,Terrain));}
    private void ReconcileLayerSites(int tick,List<Building> buildings) {
        if(frontierName==null || shared==null || drawing!=null || frontierThreat>0)return;
        foreach(var site in curtain.Where(p=>p.Mapper==WallMapper || IsStoneGateMapper(p.Mapper))) {
            var t=Terrain(site.X,site.Y);
            if(StandingWall(t) || buildings.Any(b=>b.Id==t.structure_layer && (b.Owner==seat || alliedLords.Contains(b.Owner)) && (TeamEnclosure.Gate(b.Type) || TeamEnclosure.Tower(b.Type))))ObserveLayerSite(site);
        }
        foreach(var failed in curtain.Where(s=>CastleTowerMapper(s.Mapper) && s.Tries>=6 && !buildings.Any(b=>b.Owner==seat && b.Type==TowerStructureForMapper(s.Mapper) && SupportDistance(b.X,b.Y,s.X,s.Y)<=3)).ToArray()) {
            var post=shared.Sites.FirstOrDefault(s=>s.Mapper==failed.Mapper && s.X==failed.X && s.Y==failed.Y);if(post==null)continue;
            shared.Sites.RemoveAll(s=>s==post || s.ForTower==post);RefreshCurtain();
            LayerStatus(tick,"constrained tower site refused six funded attempts at "+failed.X+","+failed.Y+"; retaining seal/access priority without a fixed tower-count lock");
            if(wallPlanPath!=null && seat==shared.Keeps.Min(k=>k.Owner))PublishFrontierWall();
        }
    }
    private bool InnerLayerReady(List<Building> buildings,out string reason) {
        var inner=InnerLayer;
        if(inner==null) {reason="keep enclosure not planned";return false;}
        if(!inner.LayerFunctional(buildings,Terrain,closedWorkerGates.Keys,out reason))return false;
        var promises=LayerSlots(inner,buildings,1);
        if(promises.Count==0) {reason="no protected essential footprint can be reserved";return false;}
        reason="functional first course; essential footprints reserved; optional defenses remain incremental";return true;
    }
    private int LayerGoal(Plan plan,int ordinary,List<Building> own) {
        if(frontierName==null || InnerLayer==null || !LayerCore.Contains(plan.Building.Name))return ordinary;
        return own.Any(b=>b.Type==plan.Type && InnerLayer.ContainsInterior(b.X,b.Y,2))?ordinary:Math.Max(ordinary,own.Count(b=>b.Type==plan.Type)+1);
    }
    private int layerPlacementTick,nextLayerService,nextLayerServiceStone;
    private readonly Dictionary<string,int> layerRejectedSites=new Dictionary<string,int>(),layerServiceDiagnostics=new Dictionary<string,int>();
    private sealed class LayerServiceAttempt {public string Name;public int Type,X,Y,Tick;public HashSet<int> PriorIds;}
    private readonly Dictionary<string,int> layerPlacementRetryAfter=new Dictionary<string,int>();
    private readonly List<LayerServiceAttempt> layerServiceAttempts=new List<LayerServiceAttempt>();
    private readonly List<object> castleServiceChanges=new List<object>();
    private static string ServiceSite(string name,int x,int y) {return name+":"+x+":"+y;}
    private void ServiceDiagnostic(int tick,string name,string state,string reason,E.PlayStateReturnData* hud,int x=0,int y=0) {
        string key=name+":"+state+":"+reason;int last;
        if(state=="waiting" && layerServiceDiagnostics.TryGetValue(key,out last) && tick-last<3000)return;
        layerServiceDiagnostics[key]=tick;
        castleServiceChanges.Add(new{tick,seat,name,state,reason,x,y,gold=hud->gold,food=hud->total_food,wood=hud->resources[GoodWood],stone=hud->resources[GoodStone],population=hud->population});
        Log(tick,"Castle service "+name+" "+state+": "+reason+" at "+x+","+y+"; gold "+hud->gold+", food "+hud->total_food+", wood "+hud->resources[GoodWood]+", stone "+hud->resources[GoodStone]+".");
    }
    private void ObserveLayerServiceAttempts(int tick,List<Building> buildings,E.PlayStateReturnData* hud) {
        layerPlacementTick=tick;
        foreach(var attempt in layerServiceAttempts.Where(a=>tick-a.Tick>=20).ToArray()) {
            bool seen=buildings.Any(b=>!attempt.PriorIds.Contains(b.Id) && b.Owner==seat && b.Type==attempt.Type && SupportDistance(b.X,b.Y,attempt.X,attempt.Y)<=4);
            if(!seen)layerRejectedSites[ServiceSite(attempt.Name,attempt.X,attempt.Y)]=tick+3000;
            ServiceDiagnostic(tick,attempt.Name,seen?"observed":"refused",seen?"native building observed":"no native building after build-tool request; cool down cursor and try another",hud,attempt.X,attempt.Y);
            layerServiceAttempts.Remove(attempt);
        }
    }
    private bool LayerGatePresent(Site site,List<Building> buildings) {
        return buildings.Any(b=>(b.Owner==seat || alliedLords.Contains(b.Owner)) && TeamEnclosure.Gate(b.Type) && SupportDistance(b.X,b.Y,site.X,site.Y)<=3);
    }
    private void TrackLayerServiceRequest(int tick,Plan plan,List<Building> buildings,E.PlayStateReturnData* hud,int x,int y) {
        string name=plan.Building.Name;
        if(frontierName==null || !LayerCore.Contains(name) && !LayerManufacturing(name) && name!="post")return;
        layerServiceAttempts.Add(new LayerServiceAttempt{Name=name,Type=plan.Type,X=x,Y=y,Tick=tick,PriorIds=new HashSet<int>(buildings.Select(b=>b.Id))});
        ServiceDiagnostic(tick,name,"requested","native build tool requested; awaiting a new matching structure identity",hud,x,y);
    }
    private bool HasObservedLayerBreach(List<Building> buildings) {
        if(frontierName==null)return false;
        return previousPerimeters.Concat(shared==null?Enumerable.Empty<TeamEnclosure>():new[]{shared}).SelectMany(p=>p.Sites).Select(LocalSite)
            .Any(p=>(p.Mapper==WallMapper && !p.TowerAccess || IsStoneGateMapper(p.Mapper)) && layerObservedSites.Contains(LayerSiteKey(p)) &&
                !(p.Mapper==WallMapper?StandingWall(Terrain(p.X,p.Y)) || buildings.Any(b=>b.Id==Terrain(p.X,p.Y).structure_layer && (b.Owner==seat || alliedLords.Contains(b.Owner)) && (TeamEnclosure.Gate(b.Type)||TeamEnclosure.Tower(b.Type))):LayerGatePresent(p,buildings)));
    }
    private bool LayerOptionalDefenseFunded(E.PlayStateReturnData* hud,List<Building> buildings) {
        return frontierName==null || CastleServicePolicy.OptionalDefenseFunded(buildings.Any(b=>b.Owner==seat && b.Type==StoneBarracks),buildings.Any(b=>b.Owner==seat && b.Type==Armoury),hud->gold,hud->total_food);
    }
    private bool FundLayerServices(int tick,E.PlayStateReturnData* hud) {
        if(frontierName==null || InnerLayer==null || Count(counts,Market)==0 || Count(counts,StoneBarracks)>0 || tick<nextLayerServiceStone || hud->resources[GoodStone]>=15 || hud->total_food<20)return false;
        int quote=hud->trade_buy_costs[GoodStone];
        if(quote<=0 || hud->gold<300+quote || !TryBuyFrontierGoods(hud,Enums.Goods.STORED_STONE_BLOCKS,300))return false;
        nextLayerServiceStone=tick+300;
        ServiceDiagnostic(tick,"barracks","funding","buy native stone batch for protected first 15-stone service allocation",hud);return true;
    }
    private bool BuildLayerServices(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings,Battlefield board) {
        if(frontierName==null || InnerLayer==null || drawing!=null || tick<nextLayerService)return false;
        bool breach=HasObservedLayerBreach(buildings);
        foreach(string name in new[]{"granary","market","post","mill","bakery","barracks","armoury","fletcher"}) {
            var option=BuildOption.Find(name);int type=(int)option.Structure,count=own.Count(b=>b.Type==type);
            // The first Copper recruiting orders share one timed native readback path.
            if(CopperNeedsInitialRecruitSite(type))continue;
            int target=name=="bakery" && hud->total_food<60?3:1;
            if(count>=target || name=="mill" && !own.Any(b=>b.Type==WheatFarm) || name=="bakery" && !own.Any(b=>b.Type==Mill) || name=="fletcher" && (!own.Any(b=>b.Type==StoneBarracks) || !own.Any(b=>b.Type==Armoury)))continue;
            if(breach && name=="barracks")continue; // the next stone job repairs the observed breach
            if(!CastleServicePolicy.CanBuild(name,hud->resources[GoodWood],hud->resources[GoodStone],hud->gold,hud->total_food)) {ServiceDiagnostic(tick,name,"waiting","service resource floors not met",hud);continue;}
            int x=home.X,y=home.Y;var plan=new Plan(name,target,40);
            if(!CopperTimberBuildAllowed(plan,hud)) {ServiceDiagnostic(tick,name,"waiting","preserving Copper timber reserve",hud);continue;}
            if(!EstateBuildReady(plan,hud) || !WorkforceMayBuild(plan,hud))continue;
            if(!LayerPlacement(plan,buildings,ref x,ref y)) {ServiceDiagnostic(tick,name,"waiting","no clear named or alternate service cursor",hud);continue;}
            string why;
            if(!EstatePlacement(plan,own,buildings,x,y,Terrain(x,y),out why)) {ServiceDiagnostic(tick,name,"waiting",why,hud,x,y);continue;}
            if(!TryFrontierSettlementBuild(plan,tick,hud,own,board,x,y,why))continue;
            TrackLayerServiceRequest(tick,plan,buildings,hud,x,y);
            nextLayerService=tick+200;return true;
        }
        return false;
    }
    private TeamEnclosure LayerServiceRegion(string name) {
        if(frontierName==null || InnerLayer==null)return null;
        if(LayerCore.Contains(name))return InnerLayer;
        return LayerManufacturing(name) || name=="post" ? (ringStage>=2?shared:InnerLayer) : null;
    }
    private HashSet<int> StockpileExpansionReserve(List<Building> buildings,TeamEnclosure region,Func<int,int,E.LogicDebugInfo> terrain=null) {
        var read=terrain ?? layerTerrain;
        if(buildings==null || read==null)return new HashSet<int>();
        var ownStockpiles=buildings.Where(b=>b.Owner==seat && b.Type==Stockpile).ToList();
        if(ownStockpiles.Count==0)return new HashSet<int>();
        Func<int,int,bool> wallReserved=(px,py)=>Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py) || FrontierMineralReserved(Stockpile,px,py);
        Func<int,int,bool> eligible=(px,py)=>StockpileExpansionSiteEligible(buildings,px,py,read);
        Func<int,int,bool> inRegion=region==null ? eligible : (px,py)=>region.ContainsInterior(px,py,3) && eligible(px,py);
        var reserved=CastleServicePolicy.ReservedStockpileExpansionTiles(ownStockpiles,read,wallReserved,inRegion);
        if(reserved.Count==0 && region!=null)
            reserved=CastleServicePolicy.ReservedStockpileExpansionTiles(ownStockpiles,read,wallReserved,eligible);
        return reserved;
    }
    private bool StockpileExpansionBlocked(int type,int x,int y,List<Building> buildings,HashSet<int> reserve=null) {
        if(type==Stockpile)return false;
        var tiles=reserve ?? StockpileExpansionReserve(buildings,InnerLayer);
        if(tiles.Count==0)return false;
        int r=(type==StoneBarracks || type==MercenaryPost || type==BedouinStockade ||
            type==Armoury || type==EngineersGuild || type==Market || type==Mill) ? 3 : 2;
        for(int dx=-r;dx<=r;dx++)for(int dy=-r;dy<=r;dy++) {
            int px=x+dx,py=y+dy;
            if(GameWorld.ContainsCoordinate(px,py) && tiles.Contains(px*GameWorld.NativeWidth+py))return true;
        }
        return false;
    }
    private bool UnbuiltCorePadOverlaps(TeamEnclosure region,List<Building> buildings,int px,int py) {
        foreach(var p in LayerSlots(region,buildings,1)) {
            if(p.Purpose=="stockpile" || p.Purpose=="core reserve")continue;
            var opt=BuildOption.Find(p.Purpose);
            if(opt!=null && buildings.Any(b=>b.Owner==seat && b.Type==(int)opt.Structure))continue;
            if(Math.Abs(p.X-px)<5 && Math.Abs(p.Y-py)<5)return true;
        }
        return false;
    }
    private bool LayerPlacement(Plan plan,List<Building> buildings,ref int x,ref int y,Func<int,int,bool> candidateAllowed=null,HashSet<int> existingStockpileReserve=null) {
        if(frontierName==null || InnerLayer==null)return true;
        bool core=LayerCore.Contains(plan.Building.Name);
        var region=LayerServiceRegion(plan.Building.Name);
        int retry;
        if(region!=null && (layerServiceAttempts.Any(a=>a.Name==plan.Building.Name) ||
            candidateAllowed==null && layerPlacementRetryAfter.TryGetValue(plan.Building.Name,out retry) && layerPlacementTick<retry))return false;
        var stockpileReserve=plan.Type==Stockpile ? null : (existingStockpileReserve ?? StockpileExpansionReserve(buildings,InnerLayer));
        if(region==null) {
            var capacity = layerCapacity.Values.SelectMany(s=>s).ToArray();
            int px=x,py=y;
            bool free = !capacity.Any(s=>Math.Abs(s.X-px)<7 && Math.Abs(s.Y-py)<7) &&
                !StockpileExpansionBlocked(plan.Type,px,py,buildings,stockpileReserve);
            if (plan.Type != Hovel || free) return free;
            return FindLayerHousingSite(capacity,stockpileReserve,ref x,ref y);
        }
        if(plan.Building.Name=="stockpile") {
            int px=x,py=y;
            if(region.ContainsInterior(px,py,3) && !UnbuiltCorePadOverlaps(region,buildings,px,py))return true;
            var ownStockpiles=buildings.Where(b=>b.Owner==seat && b.Type==Stockpile).ToList();
            Func<int,int,bool> wallReserved=(tx,ty)=>Reserved(tx,ty) || reservedOuter!=null && reservedOuter.Reserved(tx,ty) || FrontierMineralReserved(Stockpile,tx,ty);
            var inRegion=CastleServicePolicy.StockpileExpansionCandidates(ownStockpiles,layerTerrain,wallReserved,
                (tx,ty)=>region.ContainsInterior(tx,ty,3) && StockpileExpansionSiteEligible(buildings,tx,ty));
            if(region.ContainsInterior(px,py,3))
                return !inRegion.Any(c=>{
                    int until;
                    bool cooling=stockpileSiteRetryAfter.TryGetValue(EstateCell(c.X,c.Y),out until) && stockpilePlacementClock<until;
                    return !cooling && !UnbuiltCorePadOverlaps(region,buildings,c.X,c.Y);
                });
            return inRegion.Count==0;
        }
        var promises=LayerSlots(InnerLayer,buildings,1);
        var candidates=new List<TeamEnclosure.CapacitySite>();
        if(core)candidates.AddRange(promises.Where(p=>p.Purpose==plan.Building.Name || p.Purpose=="core reserve").OrderBy(p=>p.Purpose==plan.Building.Name?0:1));
        candidates.AddRange(LayerSlots(region,buildings,region==InnerLayer?1:2));
        // A speculative pad is a preference, not the only permitted native site.
        for(int d=8;d<=44;d+=4)for(int dx=-d;dx<=d;dx+=4)for(int dy=-d;dy<=d;dy+=4)
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d)candidates.Add(new TeamEnclosure.CapacitySite{X=home.X+dx,Y=home.Y+dy,Purpose="service fallback",Size=6});
        foreach(var slot in candidates) {
            int sx=slot.X,sy=slot.Y,until;
            if(!region.ContainsInterior(sx,sy,4) || layerRejectedSites.TryGetValue(ServiceSite(plan.Building.Name,sx,sy),out until) && layerPlacementTick<until)continue;
            if(promises.Any(p=>p.Purpose!=plan.Building.Name && p.Purpose!="core reserve" && Math.Abs(p.X-sx)<7 && Math.Abs(p.Y-sy)<7))continue;
            string reason;
            if(!CastleServicePolicy.ClearCursor(sx,sy,layerTerrain,(px,py)=>region.Reserved(px,py) || FrontierMineralReserved(plan.Type,px,py) || FrontierResourceReserved(px,py) || FrontierMoatGroundReserved(px,py) || stockpileReserve.Contains(px*GameWorld.NativeWidth+py),out reason))continue;
            if(candidateAllowed!=null && !candidateAllowed(sx,sy))continue;
            x=sx;y=sy;return true;
        }
        // Failed geometric searches must not re-read the whole native courtyard
        // every ten ticks while other economy jobs could make useful progress.
        layerPlacementRetryAfter[plan.Building.Name]=layerPlacementTick+600;
        return false;
    }
    private bool FindLayerHousingSite(TeamEnclosure.CapacitySite[] protectedPads,HashSet<int> stockpileReserve,ref int x,ref int y) {
        // Housing remains useful before the estate can reinforce the curtain.
        // Try nearby ordinary land without taking a promised service pad or reserved stockpile pad.
        var available = new List<int[]>();
        for (int radius=8;radius<=36;radius+=4) {
            for (int dx=-radius;dx<=radius;dx+=4) {
                for (int dy=-radius;dy<=radius;dy+=4) {
                    if (Math.Max(Math.Abs(dx),Math.Abs(dy))!=radius) continue;
                    int px=home.X+dx,py=home.Y+dy;
                    if (protectedPads.Any(p=>Math.Abs(p.X-px)<7 && Math.Abs(p.Y-py)<7)) continue;
                    string reason;
                    if (!CastleServicePolicy.ClearCursor(px,py,layerTerrain,
                        (tx,ty)=>Reserved(tx,ty) || reservedOuter!=null && reservedOuter.Reserved(tx,ty) ||
                            stockpileReserve!=null && stockpileReserve.Contains(tx*GameWorld.NativeWidth+ty),
                        out reason) || !EstateApproach(px,py,home.X,home.Y)) continue;
                    available.Add(new[]{px,py});
                    if (available.Count==4) {
                        var best=available[Count(trials,Hovel)%available.Count];
                        x=best[0];y=best[1];
                        return true;
                    }
                }
            }
        }
        if (available.Count==0) return false;
        var choice=available[Count(trials,Hovel)%available.Count];
        x=choice[0];y=choice[1];
        return true;
    }
    private void RecordCastleLayers(int tick,List<Building> buildings) {
        if(!recordMatch || tick%600!=0)return;
        var plans=previousPerimeters.Concat(shared==null?Enumerable.Empty<TeamEnclosure>():new[]{shared}).ToList();
        for(int i=0;i<plans.Count;i++)RecordLayer(tick,plans[i],i+1,i==0?"keep":"manufacturing section",buildings);
        if(resourcePerimeter!=null)RecordLayer(tick,resourcePerimeter,0,"resource enclosure",buildings);
        if(frontierEarlyPost!=null)castleLayerChanges.Add(new{tick,seat,tier=0,purpose="early firing post",gap=true,planned=frontierEarlyPost.Count,standing=frontierEarlyPost.Count(p=>p.Mapper==WallMapper?StandingWall(Terrain(p.X,p.Y)):p.Mapper==StairMapper?TeamEnclosure.Stair(Terrain(p.X,p.Y)):buildings.Any(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) && SupportDistance(b.X,b.Y,p.X,p.Y)<=3)),reason="open firing position; not an enclosure"});
    }
    private bool LayerCapacityObserved(TeamEnclosure.CapacitySite pad,List<Building> buildings) {
        var options=BuildOption.Catalog.Where(o=>pad.Purpose=="manufacturing"?LayerManufacturing(o.Name):o.Name==pad.Purpose).Select(o=>(int)o.Structure).ToList();
        return buildings.Any(b=>b.Owner==seat && options.Contains(b.Type) && b.Id==Terrain(pad.X,pad.Y).structure_layer);
    }
    private void RecordLayer(int tick,TeamEnclosure plan,int tier,string purpose,List<Building> buildings) {
        var army=new Battlefield().Army().Where(u=>u.Owner==seat).ToList();
        var routeSurvey=plan.SurveyGroundRoutes(buildings,Terrain,closedWorkerGates.Keys);var routes=routeSurvey.Cells;
        Func<int,int,object> routeTile=(x,y)=>{var t=Terrain(x,y);return new{x,y,structure=t.structure_layer,connection=t.path_connection_layer,linkage=t.path_linkage_layer,height=t.height_layer,ground=t.default_height_layer,wall=t.wall_gfx_layer};};
        var routeDiagnostics=new{routeSurvey.Reason,routeSurvey.AllKeepsConnected,routeSurvey.Components,reachableCells=routes.Count,seed=routeSurvey.SeedX<0?null:routeTile(routeSurvey.SeedX,routeSurvey.SeedY),candidates=routeSurvey.Seeds.Select(s=>new{s.KeepId,s.Owner,s.Reached,tile=routeTile(s.X,s.Y),s.ViaId,s.ViaType,via=routeTile(s.ViaX,s.ViaY)}).ToArray(),keeps=plan.Keeps.Select(k=>new{k.Id,k.Owner,k.X,k.Y,legacyRoof=routeTile(k.X+3,k.Y+3),campgrounds=buildings.Where(b=>b.Owner==k.Owner && b.Type==Campground && SupportDistance(b.X,b.Y,k.X+3,k.Y+3)<=12).Select(b=>new{b.Id,b.Type,b.X,b.Y,tile=routeTile(b.X,b.Y)}).ToArray(),entries=buildings.Where(b=>b.Owner==k.Owner && IsKeepDoor(b.Type) && SupportDistance(b.X,b.Y,k.X+3,k.Y+3)<=10).Select(b=>new{b.Id,b.Type,b.X,b.Y,tile=routeTile(b.X,b.Y),nearby=Enumerable.Range(-2,5).SelectMany(dx=>Enumerable.Range(-2,5).Select(dy=>routeTile(b.X+dx,b.Y+dy))).ToArray()}).ToArray()}).ToArray()};
        var gateDiagnostics=plan.Sites.Where(p=>IsStoneGateMapper(p.Mapper)).Select(p=>{
            var gate=buildings.FirstOrDefault(b=>plan.Keeps.Any(k=>k.Owner==b.Owner) && TeamEnclosure.Gate(b.Type) && SupportDistance(b.X,b.Y,p.X,p.Y)<=3);
            int dx=p.Mapper==GateEastWestMapper?1:0,dy=p.Mapper==GateNorthSouthMapper?1:0;
            var samples=Enumerable.Range(-7,15).Select(d=>{int x=p.X+d*dx,y=p.Y+d*dy;var t=Terrain(x,y);return new{x,y,d,reached=routes.Contains(x*GameWorld.NativeWidth+y),structure=t.structure_layer,connection=t.path_connection_layer,linkage=t.path_linkage_layer,height=t.height_layer,ground=t.default_height_layer,wall=t.wall_gfx_layer};}).ToArray();
            return new{mapper=p.Mapper,cursorX=p.X,cursorY=p.Y,gateId=gate==null?0:gate.Id,originX=gate==null?0:gate.X,originY=gate==null?0:gate.Y,closed=gate!=null && closedWorkerGates.ContainsKey(gate.Id),negativeOutlet=samples.First().reached,positiveOutlet=samples.Last().reached,reason=gate==null?"native gate missing":closedWorkerGates.ContainsKey(gate.Id)?"known closed gate":samples.First().reached && samples.Last().reached?"both outlets reached":"inspect observed outlet tiles/linkage",samples};
        }).ToArray();
        string reason;bool functional=plan.LayerFunctional(buildings,Terrain,closedWorkerGates.Keys,out reason);
        string optionalReason;bool access=plan.LayerAccessReady(buildings,Terrain,closedWorkerGates.Keys,out optionalReason);
        castleLayerChanges.Add(new{tick,seat,tier,purpose,functional,optionalReason,routeDiagnostics,gateDiagnostics,
            garrisons=buildings.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type)).Select(b=>new{b.Id,b.X,b.Y,crossbows=army.Count(u=>u.Type==Crossbowman && Terrain(u.X,u.Y).structure_layer==b.Id),archers=army.Count(u=>u.Type==Bow && Terrain(u.X,u.Y).structure_layer==b.Id),staffedMounts=army.Count(u=>u.Type==MountedBallista && mannedMounts.Contains(u.Serial) && Terrain(u.X,u.Y).structure_layer==b.Id)}).ToArray(),gap=!plan.LayerSealed(buildings,Terrain),access,reason,planned=plan.Sites.Count,
            standing=plan.Sites.Count(p=>p.Mapper==WallMapper?StandingWall(Terrain(p.X,p.Y)) || buildings.Any(b=>b.Id==Terrain(p.X,p.Y).structure_layer && plan.Keeps.Any(k=>k.Owner==b.Owner) && (TeamEnclosure.Tower(b.Type) || TeamEnclosure.Gate(b.Type))):p.Mapper==StairMapper?TeamEnclosure.Stair(Terrain(p.X,p.Y)):buildings.Any(b=>plan.Keeps.Any(k=>k.Owner==b.Owner) && (p.Mapper==LookoutTowerMapper?b.Type==LookoutTower:p.Mapper==SquareTowerMapper?b.Type==SquareTower:TeamEnclosure.Gate(b.Type)) && SupportDistance(b.X,b.Y,p.X,p.Y)<=3)),
            capacity=LayerSlots(plan,buildings,tier==1?1:2).Select(p=>new{p.Purpose,p.X,p.Y,p.Size,observed=LayerCapacityObserved(p,buildings)}).ToArray(),sites=plan.Sites.Select(p=>new[]{p.Mapper,p.X,p.Y,p.EndX,p.EndY}).ToArray()});
    }
    private bool LayerStaff(int tick,List<Soldier> troops,List<Soldier> foes,List<Building> sites) {
        if(frontierName==null || peaceActive || activeOrder!=null || drawing!=null || tick<nextLayerStaff || foes.Any(u=>u.Distance(home.X,home.Y)<65) || allyDefenses.Values.Any(a=>a.Helping))return false;
        var towers=sites.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) && CastleHasStairs(b)).ToList();
        var posted=new HashSet<uint>(troops.Where(u=>towers.Any(b=>Terrain(u.X,u.Y).structure_layer==b.Id)).Select(u=>u.Serial));
        var free=troops.Where(u=>u.Owner==seat && (u.Type==Crossbowman || u.Type==Bow) && !posted.Contains(u.Serial) &&
            !frontierHomeGuard.Contains(u.Serial) && !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) && !FrontierSupportReserved(u) && !frontierColumn.Contains(u.Serial) && !castlePosting.Contains(u.Serial))
            .OrderBy(u=>u.Type==Crossbowman?0:1).ThenBy(u=>u.Serial).ToList();
        foreach(var tower in towers.OrderBy(b=>b.Id)) {
            var roof=troops.Where(u=>u.Owner==seat && (u.Type==Crossbowman || u.Type==Bow) && Terrain(u.X,u.Y).structure_layer==tower.Id).ToList();
            if(roof.Count<3 && free.Count>0) {
                Order(tick,"Castle layer garrison",free.Take(3-roof.Count),tower.X+1,tower.Y+1,new int[0]);nextLayerStaff=tick+1800;return true;
            }
            // Replace one temporary archer at a time; at least three actual
            // occupants remain before making space for an incoming crossbow.
            if(roof.Count>=3 && roof.Count(u=>u.Type==Crossbowman)<3 && free.Any(u=>u.Type==Crossbowman)) {
                if(roof.Count>=(tower.Type==LookoutTower?5:18) && roof.Count>3 && roof.Any(u=>u.Type==Bow))Order(tick,"Castle layer upgrade reserve",roof.Where(u=>u.Type==Bow).Take(1),home.X+3,home.Y+3,new int[0]);
                else Order(tick,"Castle layer upgrade",free.Where(u=>u.Type==Crossbowman).Take(1),tower.X+1,tower.Y+1,new int[0]);
                nextLayerStaff=tick+1800;return true;
            }
        }
        return false;
    }
    private int LayerWidthBudget(List<Building> buildings) {
        var cells=new HashSet<int>();
        foreach(var plan in previousPerimeters.Concat(new[]{shared}))foreach(var wall in plan.Sites.Where(p=>p.Mapper==WallMapper && !p.TowerAccess)) {
            int ox=Math.Sign(wall.X-home.X-3),oy=Math.Sign(wall.Y-home.Y-3);
            bool vertical=plan.Sites.Any(p=>p.Mapper==WallMapper && p.X==wall.X && p.Y==wall.Y+1);
            if(vertical)oy=0;else ox=0;
            for(int depth=1;depth<5;depth++) {int x=wall.X+depth*ox,y=wall.Y+depth*oy;if(!OwnWall(Terrain(x,y),seat) && WallCourseClear(x,y,buildings))cells.Add(x*800+y);}
        }
        return (cells.Count+1)/2;
    }
    private void LayerSurplusTowers(int tick,E.PlayStateReturnData* hud,List<Building> buildings) {
        if(frontierName==null || shared==null || ringStage!=2 || peaceActive || tick<nextLayerExtra || drawing!=null)return;
        nextLayerExtra=tick+4000;string reason;
        if(allyDefenses.Values.Any(a=>a.Helping) || tick<reliefUntil)return;
        if(!InnerLayerReady(buildings,out reason) || !shared.LayerAccessReady(buildings,Terrain,closedWorkerGates.Keys,out reason) || hud->resources[GoodStone]<180 || hud->gold<1500 || hud->total_food<80 || frontierThreat>0)return;
        var army=new Battlefield().Army().Where(u=>u.Owner==seat).ToList();
        var towers=buildings.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type)).ToList();
        if(towers.Any(b=>army.Count(u=>(u.Type==Crossbowman || u.Type==Bow) && Terrain(u.X,u.Y).structure_layer==b.Id)<3))return;
        if(army.Count(u=>(u.Type==Crossbowman || u.Type==Bow) && !frontierHomeGuard.Contains(u.Serial) && !frontierColumn.Contains(u.Serial) && !reliefParty.Contains(u.Serial) && !reliefHomeGuard.Contains(u.Serial) && !FrontierSupportReserved(u) && !towers.Any(b=>Terrain(u.X,u.Y).structure_layer==b.Id))<3)return;
        if(seat!=shared.Keeps.Min(k=>k.Owner))return;
        if(shared.Sites.Any(p=>p.Mapper==WallMapper && !p.TowerAccess && !StandingWall(Terrain(p.X,p.Y)) && Terrain(p.X,p.Y).structure_layer==0))return;
        if(hud->resources[GoodStone]<LayerWidthBudget(buildings)+82)return;
        if(shared.AddSurplusLookout(buildings,Terrain,layerCapacity.Values.SelectMany(p=>p),previousPerimeters)) {RefreshCurtain();if(wallPlanPath!=null && seat==shared.Keeps.Min(k=>k.Owner))PublishFrontierWall();LayerStatus(tick,"surplus lookout added on an uncovered reachable approach; garrison arrival still pending");}
    }
}
