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
    private const int BreachWallEnemyBlockRadius=14,BreachGateEnemyBlockRadius=16;
    private int nextLayerSurvey,nextLayerStaff,nextLayerExtra,nextBreachPauseLog;
    private string layerFailure;
    private readonly Dictionary<TeamEnclosure,List<TeamEnclosure.CapacitySite>> layerCapacity=new Dictionary<TeamEnclosure,List<TeamEnclosure.CapacitySite>>();
    private readonly List<object> castleLayerChanges=new List<object>();
    private static readonly string[] LayerCore={"granary","armoury","barracks","market","stockpile","engineers"};
    private static bool LayerManufacturing(string name) {return new[]{"fletcher","armourer","tanner","mill","bakery","blacksmith","poleturner","brewer"}.Contains(name);}
    public int CastleLayerTier {get {return frontierName==null?0:ringStage;}}
    public string CastleLayerReason {get {return layerFailure;}}
    // Zero-gap flush moat (b1cba4cf verified 0-tile adjacency): 3x3 brush center at d=2 sits directly flush against outer wall (d=0).
    private int LayerMoatDistance {get {return 2;}}
    private bool t0BlueprintLocked;
    public bool T0BlueprintLocked {get {return t0BlueprintLocked;}}
    private int StandingTowerGarrisonSlots() {
        int lookouts=Count(counts,LookoutTower), large=Count(counts,SquareTower)+Count(counts,RoundTower);
        var source=lastSurveyOwn ?? lastSurveyBuildings;
        if(source!=null) {
            int seenLookouts=0, seenLarge=0;
            for(int i=0;i<source.Count;i++) {
                var b=source[i];
                if(b==null || b.Owner!=seat)continue;
                if(b.Type==LookoutTower)seenLookouts++;
                else if(b.Type==SquareTower || b.Type==RoundTower)seenLarge++;
            }
            if(seenLookouts>lookouts)lookouts=seenLookouts;
            if(seenLarge>large)large=seenLarge;
        }
        int cap=resourcePerimeter!=null ? 30 : 18;
        return Math.Min(cap,lookouts*3+large*6);
    }
    private TeamEnclosure InnerLayer {get {return previousPerimeters.Count>0?previousPerimeters[0]:shared;}}
    private TeamEnclosure Ring2Layer {get {return previousPerimeters.Count>=2?previousPerimeters[1]:(ringStage==2?shared:null);}}
    private TeamEnclosure Ring3Layer {get {return ringStage>=3?shared:null;}}
    private void LayerStatus(int tick,string reason) {
        if(reason==layerFailure)return;layerFailure=reason;Log(tick,"Castle layers: "+reason);
        if(recordMatch)castleLayerChanges.Add(new{tick,seat,tier=ringStage,purpose=ringStage<=1?"keep":ringStage==2?"manufacturing":"outer overflow",reason});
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
                    var matched=free.FirstOrDefault(p=>p.Purpose==purpose);
                    if(existing!=null) {
                        slots.Add(new TeamEnclosure.CapacitySite{Purpose=purpose,X=existing.X,Y=existing.Y,Size=6});
                        if(matched!=null)free.Remove(matched);
                    } else if(matched!=null) {
                        free.Remove(matched);slots.Add(matched);
                    } else if(free.Count>0) {
                        var pad=free[0];free.RemoveAt(0);pad.Purpose=purpose;slots.Add(pad);
                    }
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
        var read=layerTerrain ?? Terrain;
        int effectiveMapSize=mapMax>mapMin ? mapMax-mapMin : 800;
        var keeps=buildings.Where(b=>IsKeep(b.Type) && frontierBuilders.Contains(b.Owner));
        var group=TeamEnclosure.Cluster(home,keeps,sharedDistance>0?sharedDistance:TeamEnclosure.AlliedUnionMaxKeepDistance);
        // T0 Blueprint Lock (pre-eco): lock compact per-keep Ring 1 core + SP2 6x6 + 5 core pads (3t aisles)
        // + priority +2 projecting towers + verified stairs + flush outward belt before early eco builds.
        TeamEnclosure plan=null;
        if(group.Count==1 || wallPlanPath==null) {
            var alliedR1Keeps=buildings.Where(b=>IsKeep(b.Type) &&
                (b.Owner==seat || alliedLords.Contains(b.Owner) || frontierBuilders.Contains(b.Owner))).ToList();
            plan=TeamEnclosure.PlanRing1(new List<Building>{home},enemy,buildings,read,effectiveMapSize,alliedR1Keeps);
        }
        if(plan==null) {
            if(group.Count>1 && seat!=group.Min(k=>k.Owner))return;
            plan=FrontierWallPlan(group,enemy,buildings,null,24,1);
        }
        if(plan==null) {LayerStatus(tick,"no safe keep-capacity enclosure fits; retaining early firing front");return;}
        firstCurtain=curtain;shared=plan;reservedOuter=null;ringStage=1;enclosed=false;t0BlueprintLocked=true;
        curtain=CurtainWork().Select(LocalSite).ToList();LayerSlots(plan,buildings,1);
        nextStoneReview=0;
        string r1Detail=plan.Ring1Info!=null
            ? "T0 Ring 1 locked: C1 "+plan.Ring1Info.BaseWallStone+"st, priority "+plan.Ring1Info.PriorityTowerStone+"st, "+
              plan.Ring1Info.PriorityLookouts+" lookouts, "+plan.Ring1Info.PrioritySquares+" square, "+
              plan.Ring1Info.VerifiedRoofsP1+" P1-verified stairs, SP2="+(plan.Ring1Info.ReservedStockpile2!=null)
            : "keep blueprint: "+plan.Sites.Count(p=>p.Mapper==LookoutTowerMapper)+" lookouts, "+plan.Sites.Count(p=>p.Mapper==SquareTowerMapper)+" large towers; physical completion pending";
        LayerStatus(tick,r1Detail);
    }
    private IEnumerable<Site> LayerRepairWork() {
        if(previousPerimeters==null || layerRepairSites==null)yield break;
        foreach(var ring in previousPerimeters) {
            if(ring==null)continue;
            List<Site> work;if(!layerRepairSites.TryGetValue(ring,out work)) {work=ring.WorkFor(seat,frontierBuilders ?? new[]{seat}).Select(LocalSite).ToList();layerRepairSites[ring]=work;}
            foreach(var site in work)yield return site;
        }
    }
    private bool LayerRepairSite(Site site) {return site!=null && layerObservedSites!=null && layerObservedSites.Contains(LayerSiteKey(site));}
    private bool NeedsLayerRepair(List<Building> buildings) {var read=layerTerrain ?? Terrain;return frontierName!=null && (previousPerimeters.Any(p=>!p.LayerSealed(buildings,read)) || shared!=null && !shared.LayerSealed(buildings,read));}
    private void ReconcileLayerSites(int tick,List<Building> buildings) {
        if(frontierName==null || drawing!=null)return;
        var read=layerTerrain ?? Terrain;
        var observePool=(curtain ?? Enumerable.Empty<Site>()).Concat(LayerRepairWork());
        foreach(var site in observePool.Where(p=>p.Mapper==WallMapper && !p.TowerAccess || IsStoneGateMapper(p.Mapper))) {
            var t=read(site.X,site.Y);
            bool standing=site.Mapper==WallMapper
                ? StandingWall(t) && IsFriendlyWallOwner(t.wall_owner_layer+1) || buildings.Any(b=>b.Id==t.structure_layer && IsFriendlyWallOwner(b.Owner) && (TeamEnclosure.Gate(b.Type) || TeamEnclosure.Tower(b.Type)))
                : LayerGatePresent(site,buildings) || buildings.Any(b=>b.Id==t.structure_layer && IsFriendlyWallOwner(b.Owner) && TeamEnclosure.Gate(b.Type));
            if(standing)ObserveLayerSite(site);
        }
        if(shared==null || (!peaceActive && frontierThreat>0) || curtain==null)return;
        var ownBuildings=buildings.Where(b=>b.Owner==seat).ToList();
        foreach(var failedStair in curtain.Where(s=>(s.Mapper==StairMapper || s.TowerAccess) && !s.Confirmed &&
            FrontierAccessReady(s,ownBuildings) && IsStairSiteFailedOrObstructed(s,read,buildings) &&
            (s.Mapper==StairMapper ? !TeamEnclosure.Stair(read(s.X,s.Y)) : !StandingWall(read(s.X,s.Y)))).ToArray()) {
            if(TryRelocateFailedTowerStair(tick,failedStair,ownBuildings,buildings,read))break;
        }
        foreach(var failed in curtain.Where(s=>CastleTowerMapper(s.Mapper) && s.Tries>=6 && !buildings.Any(b=>b.Owner==seat && b.Type==TowerStructureForMapper(s.Mapper) && SupportDistance(b.X,b.Y,s.X,s.Y)<=3)).ToArray()) {
            var post=shared.Sites.FirstOrDefault(s=>s.Mapper==failed.Mapper && s.X==failed.X && s.Y==failed.Y);if(post==null)continue;
            shared.Sites.RemoveAll(s=>s==post || s.ForTower==post);
            // Restore ALL missing Ring 1 outline OR Ring 2/3 min-cut contour wall tiles across the
            // abandoned tower's footprint so the perimeter seals physically without a 3-6 tile hole.
            shared.RestoreContourWallsForRemovedTower(post,read);
            RefreshCurtain();
            LayerStatus(tick,"constrained tower site refused six funded attempts at "+failed.X+","+failed.Y+"; retaining seal/access priority without a fixed tower-count lock");
            if(wallPlanPath!=null && seat==shared.Keeps.Min(k=>k.Owner))PublishFrontierWall();
        }
    }
    private bool InnerLayerReady(List<Building> buildings,out string reason) {
        var inner=InnerLayer;
        if(inner==null) {reason="keep enclosure not planned";return false;}
        if(!inner.LayerFunctional(buildings,layerTerrain ?? Terrain,closedWorkerGates.Keys,out reason))return false;
        var promises=LayerSlots(inner,buildings,1);
        if(promises.Count==0) {reason="no protected essential footprint can be reserved";return false;}
        reason="functional first course; essential footprints reserved; optional defenses remain incremental";return true;
    }
    private int LayerGoal(Plan plan,int ordinary,List<Building> own) {
        if(frontierName==null || InnerLayer==null || !LayerCore.Contains(plan.Building.Name))return ordinary;
        if(own.Any(b=>b.Type==plan.Type && (InnerLayer.ContainsInterior(b.X,b.Y,2) ||
            shared!=null && shared.ContainsInterior(b.X,b.Y,2))))return ordinary;
        if(own.Any(b=>b.Type==plan.Type) &&
            (layerExteriorFallbackServices!=null && layerExteriorFallbackServices.Contains(plan.Building.Name) ||
             LayerServiceRefusalCount(plan.Building.Name)>=LayerSiteBlacklistThreshold))return ordinary;
        return Math.Max(ordinary,own.Count(b=>b.Type==plan.Type)+1);
    }
    private const int LayerSiteTransientCooldown=600,LayerSiteBlacklistThreshold=2;
    private int layerPlacementTick,nextLayerService,nextLayerServiceStone;
    private readonly Dictionary<string,int> layerRejectedSites=new Dictionary<string,int>(),layerServiceDiagnostics=new Dictionary<string,int>();
    private Dictionary<string,int> layerSiteRefusalCounts=new Dictionary<string,int>();
    private Dictionary<string,int> layerServiceRefusalCounts=new Dictionary<string,int>();
    private HashSet<string> layerBlacklistedSites=new HashSet<string>();
    private HashSet<string> layerExteriorFallbackServices=new HashSet<string>();
    private sealed class LayerServiceAttempt {public string Name;public int Type,X,Y,Tick;public HashSet<int> PriorIds;public HashSet<uint> PriorSerials;}
    private readonly Dictionary<string,int> layerPlacementRetryAfter=new Dictionary<string,int>();
    private readonly List<LayerServiceAttempt> layerServiceAttempts=new List<LayerServiceAttempt>();
    private readonly List<object> castleServiceChanges=new List<object>();
    private static string ServiceSite(string name,int x,int y) {return name+":"+x+":"+y;}
    private Dictionary<string,int> SiteRefusalCounts {get {return layerSiteRefusalCounts ?? (layerSiteRefusalCounts=new Dictionary<string,int>());}}
    private Dictionary<string,int> ServiceRefusalCounts {get {return layerServiceRefusalCounts ?? (layerServiceRefusalCounts=new Dictionary<string,int>());}}
    private HashSet<string> BlacklistedLayerSites {get {return layerBlacklistedSites ?? (layerBlacklistedSites=new HashSet<string>());}}
    private HashSet<string> ExteriorFallbackServices {get {return layerExteriorFallbackServices ?? (layerExteriorFallbackServices=new HashSet<string>());}}
    private bool IsLayerSiteBlacklisted(string name,int x,int y) {
        return layerBlacklistedSites!=null && layerBlacklistedSites.Contains(ServiceSite(name,x,y));
    }
    private bool IsLayerSiteRejected(string name,int x,int y) {
        string siteKey=ServiceSite(name,x,y);
        if(layerBlacklistedSites!=null && layerBlacklistedSites.Contains(siteKey))return true;
        int until;
        return layerRejectedSites!=null && layerRejectedSites.TryGetValue(siteKey,out until) && layerPlacementTick<until;
    }
    private int LayerServiceRefusalCount(string name) {
        int count;
        return layerServiceRefusalCounts!=null && layerServiceRefusalCounts.TryGetValue(name,out count)?count:0;
    }
    private void RecordLayerServiceRefusal(string name,int x,int y,int tick) {
        if(string.IsNullOrEmpty(name))return;
        string siteKey=ServiceSite(name,x,y);
        var siteCounts=SiteRefusalCounts;
        int siteCount;
        siteCounts.TryGetValue(siteKey,out siteCount);
        siteCount++;
        siteCounts[siteKey]=siteCount;
        var serviceCounts=ServiceRefusalCounts;
        int serviceCount;
        serviceCounts.TryGetValue(name,out serviceCount);
        serviceCounts[name]=serviceCount+1;
        if(siteCount>=LayerSiteBlacklistThreshold) {
            BlacklistedLayerSites.Add(siteKey);
            if(layerRejectedSites!=null)layerRejectedSites[siteKey]=int.MaxValue;
        } else if(layerRejectedSites!=null) {
            layerRejectedSites[siteKey]=tick+LayerSiteTransientCooldown;
        }
        if(layerPlacementRetryAfter!=null)layerPlacementRetryAfter.Remove(name);
    }
    private void ClearLayerServiceRefusals(string name,int x=-1,int y=-1) {
        if(string.IsNullOrEmpty(name))return;
        if(layerServiceRefusalCounts!=null)layerServiceRefusalCounts.Remove(name);
        if(layerPlacementRetryAfter!=null)layerPlacementRetryAfter.Remove(name);
        if(x>=0 && y>=0) {
            string siteKey=ServiceSite(name,x,y);
            if(layerSiteRefusalCounts!=null)layerSiteRefusalCounts.Remove(siteKey);
            if(layerRejectedSites!=null)layerRejectedSites.Remove(siteKey);
            if(layerBlacklistedSites!=null)layerBlacklistedSites.Remove(siteKey);
        }
    }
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
            bool seen=buildings.Any(b=>b.Owner==seat && b.Type==attempt.Type &&
                SupportDistance(b.X,b.Y,attempt.X,attempt.Y)<=4 &&
                (!attempt.PriorIds.Contains(b.Id) || attempt.PriorSerials!=null && !attempt.PriorSerials.Contains(b.Serial)));
            // Keep waiting while settlement readback is still awaiting native confirmation across
            // its 80-native-tick serial window instead of recording a premature refusal at 20 ticks.
            if(!seen && settlementRequests!=null && settlementRequests.ContainsKey(attempt.Type))continue;
            if(!seen)RecordLayerServiceRefusal(attempt.Name,attempt.X,attempt.Y,tick);
            else ClearLayerServiceRefusals(attempt.Name,attempt.X,attempt.Y);
            ServiceDiagnostic(tick,attempt.Name,seen?"observed":"refused",seen?"native building observed":
                IsLayerSiteBlacklisted(attempt.Name,attempt.X,attempt.Y)
                    ?"native building refused repeatedly; site permanently blacklisted for exterior/Tier-2 fallback"
                    :"no native building after build-tool request; cool down cursor and try another",hud,attempt.X,attempt.Y);
            layerServiceAttempts.Remove(attempt);
        }
    }
    private bool LayerGatePresent(Site site,List<Building> buildings) {
        int maxDist=GateFootprintHalf(site.Mapper)+1;
        return buildings.Any(b=>(b.Owner==seat || alliedLords.Contains(b.Owner)) && TeamEnclosure.Gate(b.Type) &&
            (SupportDistance(b.X+GateStructureHalf(b.Type),b.Y+GateStructureHalf(b.Type),site.X,site.Y)<=1 ||
             SupportDistance(b.X,b.Y,site.X,site.Y)<=maxDist));
    }
    private void TrackLayerServiceRequest(int tick,Plan plan,List<Building> buildings,E.PlayStateReturnData* hud,int x,int y) {
        string name=plan.Building.Name;
        if(frontierName==null || !LayerCore.Contains(name) && !LayerManufacturing(name) && name!="post" && name!="stockade")return;
        layerServiceAttempts.Add(new LayerServiceAttempt{Name=name,Type=plan.Type,X=x,Y=y,Tick=tick,
            PriorIds=new HashSet<int>(buildings.Select(b=>b.Id)),
            PriorSerials=new HashSet<uint>(buildings.Select(b=>b.Serial))});
        ServiceDiagnostic(tick,name,"requested","native build tool requested; awaiting a new matching structure identity",hud,x,y);
    }
    private bool BreachRepairBlockedByEnemies(Site site,List<Soldier> enemies=null) {
        if(site==null)return false;
        var hostile=enemies ?? observedAllEnemyUnits ?? observedEnemyTroops;
        if(hostile==null || hostile.Count==0)return false;
        int radius=IsStoneGateMapper(site.Mapper) ? BreachGateEnemyBlockRadius : BreachWallEnemyBlockRadius;
        for(int i=0;i<hostile.Count;i++) {
            var foe=hostile[i];
            if(Opposes(foe.Owner) && foe.Distance(site.X,site.Y)<=radius)return true;
        }
        return false;
    }
    private bool BreachRepairBlockedByFriendlyUnit(Site site,List<Soldier> ownTroops=null) {
        if(site==null)return false;
        var friends=ownTroops ?? observedOwnTroops;
        if(friends==null || friends.Count==0)return false;
        int pad=IsStoneGateMapper(site.Mapper) ? 2 : 0;
        for(int i=0;i<friends.Count;i++) {
            var unit=friends[i];
            if(unit.Owner==seat && unit.Elevation==0 && unit.Distance(site.X,site.Y)<=pad)return true;
        }
        return false;
    }
    private static long CurtainSiteRingLookupKey(int mapper,int x,int y) {
        return ((long)mapper << 32) | ((long)(x & 0xFFFF) << 16) | (uint)(y & 0xFFFF);
    }
    private Dictionary<long,TeamEnclosure> BuildCurtainRingLookup() {
        var map=new Dictionary<long,TeamEnclosure>();
        if(shared!=null && shared.Sites!=null) {
            for(int i=0;i<shared.Sites.Count;i++) {
                var p=shared.Sites[i];
                if(p!=null)map[CurtainSiteRingLookupKey(p.Mapper,p.X,p.Y)]=shared;
            }
        }
        if(previousPerimeters!=null) {
            for(int r=previousPerimeters.Count-1;r>=0;r--) {
                var ring=previousPerimeters[r];
                if(ring==null || ring.Sites==null)continue;
                for(int i=0;i<ring.Sites.Count;i++) {
                    var p=ring.Sites[i];
                    if(p!=null)map[CurtainSiteRingLookupKey(p.Mapper,p.X,p.Y)]=ring;
                }
            }
        }
        return map;
    }
    private TeamEnclosure RingContainingSite(Site site,Dictionary<long,TeamEnclosure> ringLookup=null) {
        if(site==null)return null;
        if(ringLookup!=null) {
            TeamEnclosure cached;
            return ringLookup.TryGetValue(CurtainSiteRingLookupKey(site.Mapper,site.X,site.Y),out cached) ? cached : null;
        }
        if(previousPerimeters!=null) {
            foreach(var ring in previousPerimeters) {
                if(ring!=null && ring.Sites!=null && ring.Sites.Any(p=>p.Mapper==site.Mapper && p.X==site.X && p.Y==site.Y))
                    return ring;
            }
        }
        if(shared!=null && shared.Sites!=null && shared.Sites.Any(p=>p.Mapper==site.Mapper && p.X==site.X && p.Y==site.Y))
            return shared;
        return null;
    }
    private bool RingHasStandingGate(TeamEnclosure ring,List<Building> buildings,List<TeamEnclosure.Site> ringGates=null) {
        if(ring==null || ring.Sites==null || buildings==null)return false;
        var gates=ringGates ?? ring.Sites.Where(p=>IsStoneGateMapper(p.Mapper)).ToList();
        for(int i=0;i<gates.Count;i++) {
            var g=gates[i];
            if(LayerGateUsable(g.X,g.Y,g.Mapper,buildings) || Tier1GateStandingDefensively(g.X,g.Y,g.Mapper,buildings))
                return true;
        }
        return false;
    }
    private bool RepairWallWouldTrapInterior(Site site,List<Building> buildings,
        bool? precomputedSharedUnderway=null,Dictionary<long,TeamEnclosure> ringLookup=null,
        Dictionary<TeamEnclosure,List<TeamEnclosure.Site>> ringGatesLookup=null) {
        if(site==null || site.Mapper!=WallMapper || site.TowerAccess || buildings==null)return false;
        var ring=RingContainingSite(site,ringLookup);
        if(ring==null || ring.Sites==null)return false;
        List<TeamEnclosure.Site> allRingGates=null;
        if(ringGatesLookup==null || !ringGatesLookup.TryGetValue(ring,out allRingGates)) {
            allRingGates=ring.Sites.Where(g=>IsStoneGateMapper(g.Mapper)).ToList();
            if(ringGatesLookup!=null)ringGatesLookup[ring]=allRingGates;
        }
        if(allRingGates.Count==0)return false;
        var ringGates=allRingGates.Where(g=>g.DividerSite==site.DividerSite).ToList();
        if(ringGates.Count==0)return false;
        var read=layerTerrain ?? Terrain;
        bool allowDefensiveClosed=ring!=shared || previousPerimeters.Count==0 ||
            (precomputedSharedUnderway ?? SharedTierWallsUnderway(read));
        var missingGates=ringGates.Where(g=>!LayerGatePresent(LocalSite(g),buildings) &&
            (previousPerimeters.Count==0 || !IsRedundantFailedGate(ring,g,buildings,read,allowDefensiveClosed))).ToList();
        if(missingGates.Any(g=>SupportDistance(site.X,site.Y,g.X,g.Y)<=GateFootprintHalf(g.Mapper)+1))return true;
        if(site.DividerSite)return false;
        if(RingHasStandingGate(ring,buildings,allRingGates))return false;
        bool hasPassableMissingGateGap=missingGates.Any(g=>{
            if(!GameWorld.ContainsCoordinate(g.X,g.Y))return false;
            var t=read(g.X,g.Y);
            return t.path_connection_layer>0 && t.structure_layer==0 && !StandingWall(t) && (t.logic_layer&MoatFlag)==0;
        });
        if(hasPassableMissingGateGap)return false;
        bool hasOtherWallGap=ring.Sites.Any(w=>w.Mapper==WallMapper && !w.TowerAccess &&
            !(w.X==site.X && w.Y==site.Y) &&
            !StandingWall(read(w.X,w.Y)) && !TeamEnclosure.NaturalBarrier(read(w.X,w.Y)) &&
            !buildings.Any(b=>b.Id==read(w.X,w.Y).structure_layer &&
                IsFriendlyWallOwner(b.Owner) && (TeamEnclosure.Gate(b.Type) || TeamEnclosure.Tower(b.Type))));
        return !hasOtherWallGap;
    }
    private List<Site> ObservedBreachedSites(List<Building> buildings) {
        var result=new List<Site>();
        if(frontierName==null || buildings==null)return result;
        var read=layerTerrain ?? Terrain;
        var seen=new HashSet<string>();
        foreach(var site in LayerRepairWork().Concat(curtain ?? Enumerable.Empty<Site>())) {
            if(!(site.Mapper==WallMapper && !site.TowerAccess || IsStoneGateMapper(site.Mapper)))continue;
            string key=LayerSiteKey(site);
            if(!layerObservedSites.Contains(key) || !seen.Add(key))continue;
            bool intact=site.Mapper==WallMapper
                ? StandingWall(read(site.X,site.Y)) || buildings.Any(b=>b.Id==read(site.X,site.Y).structure_layer &&
                    (b.Owner==seat || alliedLords.Contains(b.Owner)) && (TeamEnclosure.Gate(b.Type) || TeamEnclosure.Tower(b.Type)))
                : LayerGatePresent(site,buildings);
            if(!intact)result.Add(site);
        }
        return result;
    }
    private bool layerBreachObserved;
    private bool HasObservedLayerBreach(List<Building> buildings) {
        if(frontierName==null) {layerBreachObserved=false;return false;}
        var read=layerTerrain ?? Terrain;
        layerBreachObserved=previousPerimeters.Concat(shared==null?Enumerable.Empty<TeamEnclosure>():new[]{shared}).SelectMany(p=>p.Sites).Select(LocalSite)
            .Any(p=>(p.Mapper==WallMapper && !p.TowerAccess || IsStoneGateMapper(p.Mapper)) && layerObservedSites.Contains(LayerSiteKey(p)) &&
                !(p.Mapper==WallMapper?StandingWall(read(p.X,p.Y)) || buildings.Any(b=>b.Id==read(p.X,p.Y).structure_layer && (b.Owner==seat || alliedLords.Contains(b.Owner)) && (TeamEnclosure.Gate(b.Type)||TeamEnclosure.Tower(b.Type))):LayerGatePresent(p,buildings)));
        return layerBreachObserved;
    }
    private bool LayerOptionalDefenseFunded(E.PlayStateReturnData* hud,List<Building> buildings) {
        return frontierName==null || CastleServicePolicy.OptionalDefenseFunded(buildings.Any(b=>b.Owner==seat && b.Type==StoneBarracks),buildings.Any(b=>b.Owner==seat && b.Type==Armoury),hud->gold,hud->total_food);
    }
    private bool LayerDefenseSiteFunded(Site site,E.PlayStateReturnData* hud,List<Building> buildings) {
        if(frontierName==null)return true;
        bool hasBarracks=buildings.Any(b=>b.Owner==seat && b.Type==StoneBarracks);
        bool hasArmoury=buildings.Any(b=>b.Owner==seat && b.Type==Armoury);
        if(CastleServicePolicy.OptionalDefenseFunded(hasBarracks,hasArmoury,hud->gold,hud->total_food,IsBasicLookoutDefenseSite(site,buildings)))
            return true;
        // Prioritize funding curtain-blocking towers (e.g. Ring 1 SquareTower 113) when StoneBarracks + Armoury
        // stand and stone/gold permits, ahead of non-blocking curtain/economy spend.
        if(site!=null && IsCurtainBlockingTower(site) && hasBarracks && hasArmoury &&
            hud->gold>=200 && hud->total_food>=20 &&
            hud->resources[GoodStone]>=CurtainSiteStoneCost(site.Mapper))
            return true;
        return false;
    }
    private bool FundLayerServices(int tick,E.PlayStateReturnData* hud) {
        if(frontierName==null || InnerLayer==null || IsPeaceEcoBoom(hud) || Count(counts,Market)==0 || Count(counts,StoneBarracks)>0 || tick<nextLayerServiceStone || hud->resources[GoodStone]>=15 || hud->total_food<20 || WartimeBreadEmergencyCashFloor(hud)>0)return false;
        int quote=hud->trade_buy_costs[GoodStone];
        int availableGold=hud->gold-PendingGoldDebits(hud->game_time);
        if(quote<=0 || availableGold<300+quote || !TryBuyFrontierGoods(hud,Enums.Goods.STORED_STONE_BLOCKS,300))return false;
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
            bool millSupplied=own.Any(b=>b.Type==WheatFarm) || (FrontierEconomyActive && FrontierMillAllowedByBreadPlan()) || hud->resources[GoodWheat]>0;
            bool bakerySupplied=own.Any(b=>b.Type==Mill) || hud->resources[GoodFlour]>3 || (FrontierEconomyActive && FrontierBakeryAllowedWithoutMill());
            if(count>=target || name=="mill" && !millSupplied || name=="bakery" && !bakerySupplied ||
                name=="fletcher" && (!own.Any(b=>b.Type==Armoury) || (!IsPriorityFirstFletcherWindow(hud) && !own.Any(b=>b.Type==StoneBarracks))))continue;
            if(breach && name=="barracks")continue; // the next stone job repairs the observed breach
            if(!CastleServicePolicy.CanBuild(name,hud->resources[GoodWood],hud->resources[GoodStone],hud->gold,hud->total_food)) {ServiceDiagnostic(tick,name,"waiting","service resource floors not met",hud);continue;}
            int x=home.X,y=home.Y;var plan=new Plan(name,target,40);
            if(!CopperTimberBuildAllowed(plan,hud)) {ServiceDiagnostic(tick,name,"waiting","preserving Copper timber reserve",hud);continue;}
            if(!EstateBuildReady(plan,hud) || !WorkforceMayBuild(plan,hud))continue;
            if(!LayerPlacement(plan,buildings,ref x,ref y)) {ServiceDiagnostic(tick,name,"waiting","no clear named or alternate service cursor",hud);continue;}
            string why;
            if(!EstatePlacement(plan,own,buildings,x,y,layerTerrain(x,y),out why)) {ServiceDiagnostic(tick,name,"waiting",why,hud,x,y);continue;}
            if(!TryFrontierSettlementBuild(plan,tick,hud,own,board,x,y,why))continue;
            TrackLayerServiceRequest(tick,plan,buildings,hud,x,y);
            nextLayerService=tick+200;return true;
        }
        return false;
    }
    private static bool IsFourQuadBarracks(int type) {
        return type==StoneBarracks || type==MercenaryPost || type==BedouinStockade;
    }
    private static void FourQuadBarracksBounds(int type,out int minOff,out int maxOff) {
        if(type==MercenaryPost) { minOff=CastleServicePolicy.MercenaryPostMinOffset; maxOff=CastleServicePolicy.MercenaryPostMaxOffset; return; }
        if(type==BedouinStockade) { minOff=CastleServicePolicy.BedouinStockadeMinOffset; maxOff=CastleServicePolicy.BedouinStockadeMaxOffset; return; }
        minOff=CastleServicePolicy.StoneBarracksMinOffset; maxOff=CastleServicePolicy.StoneBarracksMaxOffset;
    }
    private static bool FourQuadBarracksFootprintValid(int type,int x,int y,Func<int,int,E.LogicDebugInfo> read,int minOff,int maxOff) {
        if(type==MercenaryPost)return CastleServicePolicy.MercenaryPostFootprintValid(x,y,read,minOff,maxOff);
        if(type==BedouinStockade)return CastleServicePolicy.BedouinStockadeFootprintValid(x,y,read,minOff,maxOff);
        return CastleServicePolicy.StoneBarracksFootprintValid(x,y,read,minOff,maxOff);
    }
    private static bool FourQuadBarracksFootprintValid(int type,int x,int y,Func<int,int,E.LogicDebugInfo> read) {
        int minOff,maxOff;
        FourQuadBarracksBounds(type,out minOff,out maxOff);
        return FourQuadBarracksFootprintValid(type,x,y,read,minOff,maxOff);
    }
    private HashSet<int> CollectPlannedCurtainClearanceTiles() {
        var rings=new List<TeamEnclosure>();
        if(InnerLayer!=null)rings.Add(InnerLayer);
        if(shared!=null && !rings.Contains(shared))rings.Add(shared);
        if(reservedOuter!=null && !rings.Contains(reservedOuter))rings.Add(reservedOuter);
        if(previousPerimeters!=null) {
            foreach(var pr in previousPerimeters)
                if(pr!=null && !rings.Contains(pr))rings.Add(pr);
        }
        var clearance=new HashSet<int>();
        int mapW=GameWorld.NativeWidth;
        Action<int,int,int> markSite=(sx,sy,mapper)=>{
            if(mapper==StairMapper)return;
            int pad=mapper==WallMapper ? 1
                : (TeamEnclosure.IsLargeGateMapper(mapper) || mapper==SquareTowerMapper || mapper==RoundTowerMapper) ? 3
                : 2;
            for(int dx=-pad;dx<=pad;dx++)for(int dy=-pad;dy<=pad;dy++) {
                int wx=sx+dx,wy=sy+dy;
                if(GameWorld.ContainsCoordinate(wx,wy))clearance.Add(wx*mapW+wy);
            }
        };
        for(int ri=0;ri<rings.Count;ri++) {
            var ringSites=rings[ri].Sites;
            if(ringSites==null)continue;
            for(int si=0;si<ringSites.Count;si++)
                markSite(ringSites[si].X,ringSites[si].Y,ringSites[si].Mapper);
        }
        if(curtain!=null) {
            for(int i=0;i<curtain.Count;i++)
                markSite(curtain[i].X,curtain[i].Y,curtain[i].Mapper);
        }
        if(frontierEarlyPost!=null) {
            for(int i=0;i<frontierEarlyPost.Count;i++)
                markSite(frontierEarlyPost[i].X,frontierEarlyPost[i].Y,frontierEarlyPost[i].Mapper);
        }
        return clearance;
    }
    private HashSet<int> CollectPlannedGateOutletTiles() {
        var outlets=new HashSet<int>();
        var rings=new List<TeamEnclosure>();
        if(InnerLayer!=null)rings.Add(InnerLayer);
        if(shared!=null && !rings.Contains(shared))rings.Add(shared);
        if(reservedOuter!=null && !rings.Contains(reservedOuter))rings.Add(reservedOuter);
        if(previousPerimeters!=null) {
            foreach(var pr in previousPerimeters)
                if(pr!=null && !rings.Contains(pr))rings.Add(pr);
        }
        int mapW=GameWorld.NativeWidth;
        for(int ri=0;ri<rings.Count;ri++) {
            var ring=rings[ri];
            var sites=ring.Sites;
            if(sites==null)continue;
            for(int si=0;si<sites.Count;si++) {
                var gs=sites[si];
                if(!IsStoneGateMapper(gs.Mapper))continue;
                for(int dx=-11;dx<=11;dx++)for(int dy=-11;dy<=11;dy++) {
                    int px=gs.X+dx,py=gs.Y+dy;
                    if(GameWorld.ContainsCoordinate(px,py) && ring.BlocksGateOutlet(px,py,true))
                        outlets.Add(px*mapW+py);
                }
            }
        }
        return outlets;
    }
    private TeamEnclosure LayerServiceRegion(string name) {
        if(frontierName==null || InnerLayer==null)return null;
        if(LayerCore.Contains(name))return InnerLayer;
        return LayerManufacturing(name) || name=="post" || name=="stockade" ? (ringStage>=2?(Ring2Layer ?? shared):InnerLayer) : null;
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
        if(ownStockpiles.Count<8 && InnerLayer!=null && InnerLayer.Ring1Info!=null && InnerLayer.Ring1Info.Stockpile2Tiles.Count>0)
            reserved.UnionWith(InnerLayer.Ring1Info.Stockpile2Tiles);
        return reserved;
    }
    private bool StockpileExpansionBlocked(int type,int x,int y,List<Building> buildings,HashSet<int> reserve=null) {
        if(type==Stockpile)return false;
        var tiles=reserve ?? StockpileExpansionReserve(buildings,InnerLayer);
        if(tiles.Count==0)return false;
        int minOff,maxOff;
        if(IsFourQuadBarracks(type)) {
            FourQuadBarracksBounds(type,out minOff,out maxOff);
        } else {
            int r=(type==Armoury || type==EngineersGuild || type==Market || type==Mill) ? 3 : 2;
            minOff=-r; maxOff=r;
        }
        for(int dx=minOff;dx<=maxOff;dx++)for(int dy=minOff;dy<=maxOff;dy++) {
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
    private static bool ServiceFootprintTouchesRoute(int sx,int sy,HashSet<int> routes,int minOff=-2,int maxOff=2) {
        if(routes==null || routes.Count==0)return false;
        int width=GameWorld.NativeWidth;
        if(!routes.Contains(sx*width+sy))return false;
        int negRim=minOff-1, posRim=maxOff+1;
        for(int offset=minOff;offset<=maxOff;offset++) {
            if(GameWorld.ContainsCoordinate(sx+offset,sy+negRim) && routes.Contains((sx+offset)*width+(sy+negRim)) ||
                GameWorld.ContainsCoordinate(sx+offset,sy+posRim) && routes.Contains((sx+offset)*width+(sy+posRim)) ||
                GameWorld.ContainsCoordinate(sx+negRim,sy+offset) && routes.Contains((sx+negRim)*width+(sy+offset)) ||
                GameWorld.ContainsCoordinate(sx+posRim,sy+offset) && routes.Contains((sx+posRim)*width+(sy+offset)))
                return true;
        }
        return false;
    }
    private bool AlliedRing1ServiceBlocked(int type,int x,int y,List<Building> buildings,Func<int,int,E.LogicDebugInfo> read) {
        if(frontierName==null || home==null || buildings==null)return false;
        // Resource/farm buildings depend on fixed oasis, mineral, and timber sites (e.g. shared allied oasis on MP-Two Falls);
        // only guard service and housing buildings away from a close teammate's solo Ring 1 contour during peace.
        if(IsFertileFarm(type) || type==Quarry || type==IronMine || type==OxTether || type==Woodcutter)return false;
        // Once Shared Allied Union Ring 2 is adopted, both close allies share one outer enclosure.
        if(shared!=null && shared.IsAlliedUnion)return false;
        int minOff,maxOff;
        bool fourQuad=IsFourQuadBarracks(type);
        if(fourQuad) {
            FourQuadBarracksBounds(type,out minOff,out maxOff);
        } else {
            int r=(type==Armoury || type==EngineersGuild || type==Market || type==Mill) ? 3 : 2;
            minOff=-r; maxOff=r;
        }
        int bx0=x+minOff, bx1=x+maxOff, by0=y+minOff, by1=y+maxOff;
        // Pads strictly inside our own solo Ring 1 interior skip the coarse ally keep-distance halo
        // (already trimmed away from ally halos), but 10x10 four-quadrant footprints must fit all four
        // corners inside our solo Ring 1 AND still never clip a close ally's standing walls, gates, or towers.
        bool insideOwnRing1=InnerLayer!=null && (fourQuad
            ? (InnerLayer.ContainsInterior(x,y,2) &&
               InnerLayer.ContainsInterior(bx0,by0,2) && InnerLayer.ContainsInterior(bx1,by0,2) &&
               InnerLayer.ContainsInterior(bx0,by1,2) && InnerLayer.ContainsInterior(bx1,by1,2))
            : InnerLayer.ContainsInterior(x,y,4));
        int ownCx=home.X+3, ownCy=home.Y+3;
        int dOwn=SupportDistance(x,y,ownCx,ownCy);
        HashSet<int> closeAllyOwners=null;
        for(int i=0;i<buildings.Count;i++) {
            var ak=buildings[i];
            if(ak==null || ak.Owner==seat || !IsKeep(ak.Type))continue;
            bool isAlly=(alliedLords!=null && alliedLords.Contains(ak.Owner)) ||
                (frontierBuilders!=null && frontierBuilders.Contains(ak.Owner));
            if(!isAlly)continue;
            if(SupportDistance(home.X,home.Y,ak.X,ak.Y)>TeamEnclosure.AlliedUnionMaxKeepDistance)continue;
            if(closeAllyOwners==null)closeAllyOwners=new HashSet<int>();
            closeAllyOwners.Add(ak.Owner);
            if(!insideOwnRing1) {
                int akCx=ak.X+3, akCy=ak.Y+3;
                int dxFp=bx0>akCx ? bx0-akCx : (akCx>bx1 ? akCx-bx1 : 0);
                int dyFp=by0>akCy ? by0-akCy : (akCy>by1 ? akCy-by1 : 0);
                int fpAllyDist=Math.Max(dxFp,dyFp);
                int dAlly=SupportDistance(x,y,akCx,akCy);
                // Respect a close teammate's solo Ring 1 footprint & contour margin during peace / pre-union
                // (prevents cross-ally collision such as MP-Two Falls BedouinStockade / EngineersGuild / Fletcher / Armourer
                // landing onto the ally's Ring 1 wall contour and blocking Shared Allied Union Ring 2).
                if(fpAllyDist<=27 && Math.Min(dAlly,fpAllyDist)<=dOwn+4)return true;
            }
        }
        if(closeAllyOwners==null)return false;
        int allyPad=insideOwnRing1 ? 1 : 3;
        for(int i=0;i<buildings.Count;i++) {
            var b=buildings[i];
            if(b==null || !closeAllyOwners.Contains(b.Owner))continue;
            if(!TeamEnclosure.Gate(b.Type) && !TeamEnclosure.Tower(b.Type))continue;
            int fortHalf=TeamEnclosure.Gate(b.Type) ? GateStructureHalf(b.Type) : (b.Type==LookoutTower ? 1 : 3);
            int fx0=b.X, fx1=b.X+fortHalf*2, fy0=b.Y, fy1=b.Y+fortHalf*2;
            if(bx1+allyPad>=fx0 && bx0-allyPad<=fx1 && by1+allyPad>=fy0 && by0-allyPad<=fy1)return true;
        }
        if(read!=null) {
            int x0=Math.Max(0,bx0-allyPad), x1=Math.Min(GameWorld.NativeWidth-1,bx1+allyPad);
            int y0=Math.Max(0,by0-allyPad), y1=Math.Min(GameWorld.NativeWidth-1,by1+allyPad);
            for(int px=x0;px<=x1;px++) for(int py=y0;py<=y1;py++) {
                var t=read(px,py);
                if(TeamEnclosure.Wall(t) && closeAllyOwners.Contains(t.wall_owner_layer+1))return true;
            }
        }
        return false;
    }

    private bool IsValidHovelTile(int px,int py,List<Building> buildings,TeamEnclosure.CapacitySite[] capacity,HashSet<int> stockpileReserve) {
        if(!GameWorld.ContainsCoordinate(px,py))return false;
        if(Reserved(px,py) || reservedOuter!=null && reservedOuter.Reserved(px,py))return false;
        if(shared!=null && shared.IsDividerExclusion(px,py) ||
            previousPerimeters!=null && previousPerimeters.Any(p=>p.IsDividerExclusion(px,py)))return false;
        if(FrontierMineralReserved(Hovel,px,py) || FrontierMoatGroundReserved(px,py) || IsLushFarmReserved(px,py))return false;
        if(capacity!=null && capacity.Any(s=>Math.Abs(s.X-px)<7 && Math.Abs(s.Y-py)<7))return false;
        if(StockpileExpansionBlocked(Hovel,px,py,buildings,stockpileReserve))return false;
        if(FootprintHitsPlannedStairPad(Hovel,px,py))return false;
        if(FootprintOverlapsInFlightSettlement(Hovel,px,py))return false;
        if(IsSettlementSiteRejected(Hovel,px,py))return false;
        if(home!=null && !WithinKeepEstate(home,buildings,px,py))return false;
        var read=layerTerrain ?? Terrain;
        if(AlliedRing1ServiceBlocked(Hovel,px,py,buildings,read))return false;
        if(read!=null) {
            var tile=read(px,py);
            if(tile.structure_layer!=0 || tile.path_connection_layer<=0 || TeamEnclosure.Wall(tile) ||
                (tile.logic_layer & (MoatFlag | PlannedMoatFlag | TeamEnclosure.NaturalBarrierMask | 0x80 | TeamEnclosure.MarshFlag))!=0)
                return false;
        }
        return true;
    }

    private bool LayerPlacement(Plan plan,List<Building> buildings,ref int x,ref int y,Func<int,int,bool> candidateAllowed=null,HashSet<int> existingStockpileReserve=null,bool respectRetryAfter=true,Func<int,int,int> externalCooldownUntil=null,int settlementClock=-1) {
        if(frontierName==null)return true;
        if(InnerLayer==null) {
            if(plan.Type==Hovel && home!=null) {
                var sr=existingStockpileReserve ?? StockpileExpansionReserve(buildings,null);
                var emptyCap=new TeamEnclosure.CapacitySite[0];
                if(IsValidHovelTile(x,y,buildings,emptyCap,sr))return true;
                return FindLayerHousingSite(emptyCap,sr,buildings,ref x,ref y);
            }
            if(FootprintOverlapsInFlightSettlement(plan.Type,x,y) || IsSettlementSiteRejected(plan.Type,x,y,settlementClock))return false;
            if(AlliedRing1ServiceBlocked(plan.Type,x,y,buildings,layerTerrain ?? Terrain))return false;
            if(IsFourQuadBarracks(plan.Type)) {
                var read=layerTerrain ?? Terrain;
                int bMin,bMax;
                FourQuadBarracksBounds(plan.Type,out bMin,out bMax);
                if(!FourQuadBarracksFootprintValid(plan.Type,x,y,read,bMin,bMax))return false;
                for(int dx=bMin;dx<=bMax;dx++)
                    for(int dy=bMin;dy<=bMax;dy++)
                        if(Reserved(x+dx,y+dy) || reservedOuter!=null && reservedOuter.Reserved(x+dx,y+dy) ||
                            FrontierMineralReserved(plan.Type,x+dx,y+dy) || TileBlockedByInFlightSettlement(x+dx,y+dy))return false;
            }
            return true;
        }
        bool core=LayerCore.Contains(plan.Building.Name);
        var region=LayerServiceRegion(plan.Building.Name);
        int retry;
        if(region!=null && (layerServiceAttempts.Any(a=>a.Name==plan.Building.Name) ||
            respectRetryAfter && layerPlacementRetryAfter.TryGetValue(plan.Building.Name,out retry) && layerPlacementTick<retry))return false;
        var stockpileReserve=plan.Type==Stockpile ? null : (existingStockpileReserve ?? StockpileExpansionReserve(buildings,InnerLayer));
        if(region==null) {
            var capacity = layerCapacity.Values.SelectMany(s=>s).ToArray();
            int px=x,py=y;
            if(plan.Type==Hovel) {
                if(IsValidHovelTile(px,py,buildings,capacity,stockpileReserve))return true;
                return FindLayerHousingSite(capacity,stockpileReserve,buildings,ref x,ref y);
            }
            bool free = !capacity.Any(s=>Math.Abs(s.X-px)<7 && Math.Abs(s.Y-py)<7) &&
                !StockpileExpansionBlocked(plan.Type,px,py,buildings,stockpileReserve) &&
                !FootprintHitsPlannedStairPad(plan.Type,px,py) &&
                !FootprintOverlapsInFlightSettlement(plan.Type,px,py) &&
                !IsSettlementSiteRejected(plan.Type,px,py,settlementClock) &&
                !AlliedRing1ServiceBlocked(plan.Type,px,py,buildings,layerTerrain ?? Terrain);
            return free;
        }
        if(plan.Building.Name=="stockpile") {
            int px=x,py=y;
            if(IsStockpileSiteBlacklisted(px,py) || FootprintOverlapsInFlightSettlement(Stockpile,px,py))return false;
            if(region.ContainsInterior(px,py,3) && !UnbuiltCorePadOverlaps(region,buildings,px,py))return true;
            var ownStockpiles=buildings.Where(b=>b.Owner==seat && b.Type==Stockpile).ToList();
            Func<int,int,bool> wallReserved=(tx,ty)=>Reserved(tx,ty) || reservedOuter!=null && reservedOuter.Reserved(tx,ty) || FrontierMineralReserved(Stockpile,tx,ty);
            var inRegion=CastleServicePolicy.StockpileExpansionCandidates(ownStockpiles,layerTerrain,wallReserved,
                (tx,ty)=>region.ContainsInterior(tx,ty,3) && StockpileExpansionSiteEligible(buildings,tx,ty));
            if(region.ContainsInterior(px,py,3))
                return !inRegion.Any(c=>!IsStockpileSiteCooling(c.X,c.Y,stockpilePlacementClock) &&
                    !IsStockpileSiteBlacklisted(c.X,c.Y) && !UnbuiltCorePadOverlaps(region,buildings,c.X,c.Y));
            return !inRegion.Any(c=>!IsStockpileSiteCooling(c.X,c.Y,stockpilePlacementClock) &&
                !IsStockpileSiteBlacklisted(c.X,c.Y));
        }
        string name=plan.Building.Name;
        var own=buildings.Where(b=>b.Owner==seat).ToList();
        var promises=LayerSlots(InnerLayer,buildings,1);
        var candidates=new List<TeamEnclosure.CapacitySite>();
        var seenInner=new HashSet<int>();
        Action<TeamEnclosure.CapacitySite> addInner=slot=>{
            if(GameWorld.ContainsCoordinate(slot.X,slot.Y) && seenInner.Add(slot.X*GameWorld.NativeWidth+slot.Y))
                candidates.Add(slot);
        };
        if(core)foreach(var p in promises.Where(p=>p.Purpose==name || p.Purpose=="core reserve").OrderBy(p=>p.Purpose==name?0:1))addInner(p);
        foreach(var p in LayerSlots(region,buildings,region==InnerLayer?1:2))addInner(p);
        // A speculative pad is a preference, not the only permitted native site.
        for(int d=8;d<=44;d+=4)for(int dx=-d;dx<=d;dx+=4)for(int dy=-d;dy<=d;dy+=4)
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d)addInner(new TeamEnclosure.CapacitySite{X=home.X+dx,Y=home.Y+dy,Purpose="service fallback",Size=6});
        Func<int,int,bool> baseReserved=(px,py)=>
            region.Reserved(px,py) ||
            InnerLayer.Reserved(px,py) ||
            shared!=null && (shared.Reserved(px,py) || shared.IsDividerExclusion(px,py)) ||
            reservedOuter!=null && reservedOuter.Reserved(px,py) ||
            previousPerimeters!=null && previousPerimeters.Any(p=>p.Reserved(px,py) || p.IsDividerExclusion(px,py)) ||
            FrontierMineralReserved(plan.Type,px,py) ||
            FrontierResourceReserved(px,py) ||
            FrontierMoatGroundReserved(px,py) ||
            stockpileReserve.Contains(px*GameWorld.NativeWidth+py) ||
            TileBlockedByInFlightSettlement(px,py);
        int reserveRadius=region!=InnerLayer ? 2 : 4;
        int regionMargin=region!=InnerLayer && region.Ring2Info!=null ? 3 : 4;
        bool avoidRing1ForMfg=!core && region!=InnerLayer && (Ring3Layer!=null || region.Ring2Info!=null);
        bool isFourQuad=IsFourQuadBarracks(plan.Type);
        HashSet<int> fourQuadWallClearance=isFourQuad ? CollectPlannedCurtainClearanceTiles() : null;
        HashSet<int> fourQuadGateOutlets=isFourQuad ? CollectPlannedGateOutletTiles() : null;
        int innerGeometric=0,innerBlacklisted=0,earliestRetry=int.MaxValue;
        foreach(var slot in candidates) {
            int sx=slot.X,sy=slot.Y,until;
            if(!region.ContainsInterior(sx,sy,regionMargin))continue;
            if(avoidRing1ForMfg && InnerLayer.ContainsInterior(sx,sy,0))continue;
            if(promises.Any(p=>p.Purpose!=name && p.Purpose!="core reserve" && Math.Abs(p.X-sx)<7 && Math.Abs(p.Y-sy)<7))continue;
            if(layerServiceAttempts!=null && layerServiceAttempts.Any(a=>Math.Abs(a.X-sx)<7 && Math.Abs(a.Y-sy)<7))continue;
            if(FootprintOverlapsInFlightSettlement(plan.Type,sx,sy))continue;
            if(Reserved(sx,sy) || reservedOuter!=null && reservedOuter.Reserved(sx,sy) || FrontierMineralReserved(plan.Type,sx,sy))continue;
            if(AlliedRing1ServiceBlocked(plan.Type,sx,sy,buildings,layerTerrain))continue;
            if(StockpileExpansionBlocked(plan.Type,sx,sy,buildings,stockpileReserve))continue;
            if(FootprintHitsPlannedStairPad(plan.Type,sx,sy))continue;
            string reason;
            if(!CastleServicePolicy.ClearCursor(sx,sy,layerTerrain,baseReserved,4,reserveRadius,out reason))continue;
            if(isFourQuad) {
                int bMin,bMax;
                FourQuadBarracksBounds(plan.Type,out bMin,out bMax);
                if(!FourQuadBarracksFootprintValid(plan.Type,sx,sy,layerTerrain,bMin,bMax))continue;
                bool bClear=true;
                for(int dx=bMin;dx<=bMax && bClear;dx++)
                    for(int dy=bMin;dy<=bMax;dy++) {
                        int px=sx+dx,py=sy+dy;
                        int pKey=px*GameWorld.NativeWidth+py;
                        if(!region.ContainsInterior(px,py,0) ||
                            (avoidRing1ForMfg && InnerLayer.ContainsInterior(px,py,0)) ||
                            baseReserved(px,py) || FrontierMineralReserved(plan.Type,px,py) ||
                            fourQuadWallClearance.Contains(pKey) ||
                            fourQuadGateOutlets.Contains(pKey)) { bClear=false; break; }
                    }
                if(!bClear)continue;
            }
            string estateWhy;
            if(home!=null && !EstatePlacement(plan,own,buildings,sx,sy,layerTerrain(sx,sy),out estateWhy,isFourQuad))continue;
            if(candidateAllowed!=null && !candidateAllowed(sx,sy))continue;
            innerGeometric++;
            if(IsLayerSiteBlacklisted(name,sx,sy) || IsSettlementSiteBlacklisted(plan.Type,sx,sy)) {innerBlacklisted++;continue;}
            int coolUntil=0;
            if(layerRejectedSites!=null && layerRejectedSites.TryGetValue(ServiceSite(name,sx,sy),out until) && layerPlacementTick<until)
                coolUntil=until;
            int settleCoolUntil=SettlementSiteCooldownUntil(plan.Type,sx,sy,settlementClock);
            if(settleCoolUntil>coolUntil)coolUntil=settleCoolUntil;
            if(externalCooldownUntil!=null) {
                int extUntil=externalCooldownUntil(sx,sy);
                if(extUntil>coolUntil)coolUntil=extUntil;
            }
            if(coolUntil>0) {
                if(coolUntil<earliestRetry)earliestRetry=coolUntil;
                continue;
            }
            x=sx;y=sy;return true;
        }
        // Automatic Ring 3 connected 6x6 overflow pad spillover when Ring 2 fills up!
        if(!core && Ring3Layer!=null && Ring3Layer!=region) {
            foreach(var slot in LayerSlots(Ring3Layer,buildings,3)) {
                int sx=slot.X,sy=slot.Y,until;
                if(!Ring3Layer.ContainsInterior(sx,sy,3))continue;
                if(InnerLayer.ContainsInterior(sx,sy,0) || (Ring2Layer!=null && Ring2Layer.ContainsInterior(sx,sy,0)))continue;
                if(promises.Any(p=>p.Purpose!=name && p.Purpose!="core reserve" && Math.Abs(p.X-sx)<7 && Math.Abs(p.Y-sy)<7))continue;
                if(layerServiceAttempts!=null && layerServiceAttempts.Any(a=>Math.Abs(a.X-sx)<7 && Math.Abs(a.Y-sy)<7))continue;
                if(FootprintOverlapsInFlightSettlement(plan.Type,sx,sy))continue;
                if(Reserved(sx,sy) || reservedOuter!=null && reservedOuter.Reserved(sx,sy) || FrontierMineralReserved(plan.Type,sx,sy))continue;
                if(AlliedRing1ServiceBlocked(plan.Type,sx,sy,buildings,layerTerrain))continue;
                if(StockpileExpansionBlocked(plan.Type,sx,sy,buildings,stockpileReserve))continue;
                if(FootprintHitsPlannedStairPad(plan.Type,sx,sy))continue;
                string reason;
                if(!CastleServicePolicy.ClearCursor(sx,sy,layerTerrain,baseReserved,4,2,out reason))continue;
                if(isFourQuad) {
                    int bMin,bMax;
                    FourQuadBarracksBounds(plan.Type,out bMin,out bMax);
                    if(!FourQuadBarracksFootprintValid(plan.Type,sx,sy,layerTerrain,bMin,bMax))continue;
                    bool bClear=true;
                    for(int dx=bMin;dx<=bMax && bClear;dx++)
                        for(int dy=bMin;dy<=bMax;dy++) {
                            int px=sx+dx,py=sy+dy;
                            int pKey=px*GameWorld.NativeWidth+py;
                            if(!Ring3Layer.ContainsInterior(px,py,0) ||
                                InnerLayer.ContainsInterior(px,py,0) ||
                                (Ring2Layer!=null && Ring2Layer.ContainsInterior(px,py,0)) ||
                                baseReserved(px,py) || FrontierMineralReserved(plan.Type,px,py) ||
                                fourQuadWallClearance.Contains(pKey) ||
                                fourQuadGateOutlets.Contains(pKey)) { bClear=false; break; }
                        }
                    if(!bClear)continue;
                }
                string estateWhy;
                if(home!=null && !EstatePlacement(plan,own,buildings,sx,sy,layerTerrain(sx,sy),out estateWhy,isFourQuad))continue;
                if(candidateAllowed!=null && !candidateAllowed(sx,sy))continue;
                if(IsLayerSiteBlacklisted(name,sx,sy) || IsSettlementSiteBlacklisted(plan.Type,sx,sy))continue;
                int coolUntil=0;
                if(layerRejectedSites!=null && layerRejectedSites.TryGetValue(ServiceSite(name,sx,sy),out until) && layerPlacementTick<until)
                    coolUntil=until;
                int settleCoolUntil=SettlementSiteCooldownUntil(plan.Type,sx,sy,settlementClock);
                if(settleCoolUntil>coolUntil)coolUntil=settleCoolUntil;
                if(externalCooldownUntil!=null) {
                    int extUntil=externalCooldownUntil(sx,sy);
                    if(extUntil>coolUntil)coolUntil=extUntil;
                }
                if(coolUntil>0) {
                    if(coolUntil<earliestRetry)earliestRetry=coolUntil;
                    continue;
                }
                x=sx;y=sy;return true;
            }
        }
        bool allowFallback=
            innerGeometric==0 ||
            innerBlacklisted>=innerGeometric ||
            LayerServiceRefusalCount(name)>=LayerSiteBlacklistThreshold ||
            (layerPlacementTick>=300 && earliestRetry==int.MaxValue);
        if(allowFallback && TryLayerServiceExteriorFallback(plan,region,own,buildings,promises,stockpileReserve,baseReserved,candidateAllowed,externalCooldownUntil,ref x,ref y,settlementClock)) {
            ExteriorFallbackServices.Add(name);
            return true;
        }
        // Failed geometric searches must not re-read the whole native courtyard
        // every ten ticks while other economy jobs could make useful progress.
        layerPlacementRetryAfter[name]=earliestRetry<int.MaxValue
            ? Math.Min(layerPlacementTick+600,earliestRetry)
            : layerPlacementTick+600;
        return false;
    }
    private HashSet<int> ActingKeepRoutes(TeamEnclosure routePlan,List<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read,int margin) {
        if(routePlan==null || home==null || buildings==null || read==null)return null;
        var closed=closedWorkerGates!=null?(IEnumerable<int>)closedWorkerGates.Keys:null;
        var survey=routePlan.SurveyGroundRoutes(buildings,read,closed,margin,home.Id);
        if(survey==null || survey.Cells==null || survey.Cells.Count==0)return null;
        return survey.Seeds.Any(s=>s.KeepId==home.Id && s.Reached) ? survey.Cells : null;
    }
    private static int ExteriorBarracksRearTier(int sx,int sy,int homeX,int homeY,int enemyX,int enemyY) {
        double vx=(enemyX+3)-(homeX+3), vy=(enemyY+3)-(homeY+3);
        double vLen=Math.Sqrt(vx*vx+vy*vy);
        if(vLen<1.0)return 0;
        double dx=(sx+2.5)-(homeX+3), dy=(sy+2.5)-(homeY+3);
        double dLen=Math.Sqrt(dx*dx+dy*dy);
        double proj=(dx*vx+dy*vy)/vLen;
        if(proj<=0.0)return 0;
        if(proj<=dLen*0.35)return 1;
        return 2;
    }
    private static int ExteriorBarracksRearScore(int sx,int sy,int homeX,int homeY,int enemyX,int enemyY) {
        int tier=ExteriorBarracksRearTier(sx,sy,homeX,homeY,enemyX,enemyY);
        double vx=(enemyX+3)-(homeX+3), vy=(enemyY+3)-(homeY+3);
        double vLen=Math.Sqrt(vx*vx+vy*vy);
        double proj=vLen<1.0 ? 0.0 : (((sx+2.5)-(homeX+3))*vx+((sy+2.5)-(homeY+3))*vy)/vLen;
        int dist=SupportDistance(homeX+3,homeY+3,sx+3,sy+3);
        int weight=tier==0 ? 3 : (tier==1 ? 8 : 12);
        return tier*100000+dist*10+(int)Math.Round(proj*weight);
    }
    private static void MarkHaulCorridorBand(HashSet<int> tiles,int cx,int cy,int halfWidth) {
        int mapW=GameWorld.NativeWidth;
        for(int dx=-halfWidth;dx<=halfWidth;dx++) {
            int px=cx+dx;
            if(px<0 || px>=mapW)continue;
            int row=px*mapW;
            for(int dy=-halfWidth;dy<=halfWidth;dy++) {
                int py=cy+dy;
                if(py>=0 && py<mapW) tiles.Add(row+py);
            }
        }
    }
    private static void MarkStraightHaulCorridor(HashSet<int> tiles,int x0,int y0,int x1,int y1,int halfWidth=1) {
        int dx=x1-x0, dy=y1-y0;
        int steps=Math.Max(Math.Abs(dx),Math.Abs(dy));
        if(steps==0) { MarkHaulCorridorBand(tiles,x0,y0,halfWidth); return; }
        for(int s=0;s<=steps;s++) {
            int px=x0+(dx*s)/steps;
            int py=y0+(dy*s)/steps;
            MarkHaulCorridorBand(tiles,px,py,halfWidth);
        }
    }
    private static int MineralBuildingSpan(int type) {
        if(type==Quarry)return StoneHaulSurvey.QuarrySize;
        if(type==IronMine)return StoneHaulSurvey.IronMineSize;
        if(type==OxTether)return StoneHaulSurvey.TetherSize;
        if(type==Stockpile)return 5;
        return 8;
    }
    private HashSet<int> CollectMineralHaulCorridorTiles(List<Building> own,List<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read) {
        var corridor=new HashSet<int>();
        if(own==null || own.Count==0)return corridor;
        var producers=new List<Building>();
        var quarries=new List<Building>();
        var stockpiles=new List<Building>();
        for(int i=0;i<own.Count;i++) {
            var b=own[i];
            if(b==null)continue;
            if(b.Type==Quarry) { producers.Add(b); quarries.Add(b); }
            else if(b.Type==OxTether || b.Type==IronMine) producers.Add(b);
            else if(b.Type==Stockpile) stockpiles.Add(b);
        }
        if(producers.Count==0)return corridor;
        if(stockpiles.Count==0) {
            if(home!=null) stockpiles.Add(home);
            else return corridor;
        }
        int mapW=GameWorld.NativeWidth;
        int minX=int.MaxValue, maxX=int.MinValue, minY=int.MaxValue, maxY=int.MinValue;
        Action<int,int,int> expandBounds=(bx,by,span)=>{
            if(bx<minX)minX=bx;
            if(bx+span>maxX)maxX=bx+span;
            if(by<minY)minY=by;
            if(by+span>maxY)maxY=by+span;
        };
        for(int i=0;i<stockpiles.Count;i++) expandBounds(stockpiles[i].X,stockpiles[i].Y,MineralBuildingSpan(stockpiles[i].Type));
        for(int i=0;i<producers.Count;i++) {
            var p=producers[i];
            int pSpan=MineralBuildingSpan(p.Type);
            int px=p.X+pSpan/2, py=p.Y+pSpan/2;
            expandBounds(p.X,p.Y,pSpan);
            // Protect producer/tether exit apron so 10x10 buildings never pinch right against an ox exit.
            int apron=p.Type==OxTether ? 2 : 1;
            for(int ax=p.X-apron;ax<p.X+pSpan+apron;ax++) {
                if(ax<0 || ax>=mapW)continue;
                int row=ax*mapW;
                for(int ay=p.Y-apron;ay<p.Y+pSpan+apron;ay++)
                    if(ay>=0 && ay<mapW) corridor.Add(row+ay);
            }
            // 1) Straight-line 3-tile-wide corridor to nearest own stockpile.
            Building nearestSp=null;
            int bestSpDist=int.MaxValue;
            for(int si=0;si<stockpiles.Count;si++) {
                var sp=stockpiles[si];
                int spSpan=MineralBuildingSpan(sp.Type);
                int d=SupportDistance(px,py,sp.X+spSpan/2,sp.Y+spSpan/2);
                if(d<bestSpDist || (d==bestSpDist && (nearestSp==null || sp.Id<nearestSp.Id))) {
                    bestSpDist=d; nearestSp=sp;
                }
            }
            if(nearestSp!=null) {
                int spSpan=MineralBuildingSpan(nearestSp.Type);
                MarkStraightHaulCorridor(corridor,px,py,nearestSp.X+spSpan/2,nearestSp.Y+spSpan/2,1);
            }
            // Keep OxTether -> served Quarry link clear too.
            if(p.Type==OxTether && quarries.Count>0) {
                var served=NearestServedQuarry(quarries,p.X,p.Y);
                if(served!=null)
                    MarkStraightHaulCorridor(corridor,px,py,served.X+StoneHaulSurvey.QuarrySize/2,served.Y+StoneHaulSurvey.QuarrySize/2,1);
            }
        }
        if(read==null)return corridor;
        // 2) Bounded reverse BFS shortest walkable haul road from all own stockpiles to each quarry/tether/iron mine
        //    (catches curved ox lanes routing around walls, cliffs, or lakes through castle gates).
        var openGates=new HashSet<int>();
        if(buildings!=null) {
            for(int i=0;i<buildings.Count;i++) {
                var b=buildings[i];
                if(b!=null && TeamEnclosure.Gate(b.Type) && IsFriendlyWallOwner(b.Owner) &&
                    (closedWorkerGates==null || !closedWorkerGates.ContainsKey(b.Id)))
                    openGates.Add(b.Id);
            }
        }
        minX=Math.Max(0,minX-28); maxX=Math.Min(mapW-1,maxX+28);
        minY=Math.Max(0,minY-28); maxY=Math.Min(mapW-1,maxY+28);
        const int HaulBlockedLogic=MoatFlag | PlannedMoatFlag | TeamEnclosure.NaturalBarrierMask | 0x80;
        Func<E.LogicDebugInfo,bool> tileWalkable=t=>{
            if(t.path_connection_layer<=0 || (t.logic_layer & HaulBlockedLogic)!=0)return false;
            if(t.structure_layer!=0)return openGates.Contains(t.structure_layer);
            return !TeamEnclosure.Wall(t) && t.height_layer==t.default_height_layer;
        };
        var prev=new Dictionary<int,int>();
        var distMap=new Dictionary<int,int>();
        var q=new Queue<int>();
        for(int si=0;si<stockpiles.Count;si++) {
            var sp=stockpiles[si];
            int spSpan=MineralBuildingSpan(sp.Type);
            int baseH=read(Math.Max(0,Math.Min(mapW-1,sp.X)),Math.Max(0,Math.Min(mapW-1,sp.Y))).default_height_layer;
            for(int sx=sp.X-1;sx<=sp.X+spSpan;sx++) {
                for(int sy=sp.Y-1;sy<=sp.Y+spSpan;sy++) {
                    if(sx>=sp.X && sx<sp.X+spSpan && sy>=sp.Y && sy<sp.Y+spSpan)continue;
                    if(sx<minX || sx>maxX || sy<minY || sy>maxY)continue;
                    var t=read(sx,sy);
                    if(!tileWalkable(t) || Math.Abs(t.default_height_layer-baseH)>16)continue;
                    int k=sx*mapW+sy;
                    if(!prev.ContainsKey(k)) { prev[k]=-1; distMap[k]=0; q.Enqueue(k); }
                }
            }
        }
        int[] dx4={1,-1,0,0}, dy4={0,0,1,-1};
        const int MaxHaulBfsVisited=35000;
        while(q.Count>0 && prev.Count<MaxHaulBfsVisited) {
            int cur=q.Dequeue();
            int cx=cur/mapW, cy=cur%mapW;
            int cd=distMap[cur];
            int ch=read(cx,cy).default_height_layer;
            for(int dir=0;dir<4;dir++) {
                int nx=cx+dx4[dir], ny=cy+dy4[dir];
                if(nx<minX || nx>maxX || ny<minY || ny>maxY)continue;
                int nk=nx*mapW+ny;
                if(prev.ContainsKey(nk))continue;
                var nt=read(nx,ny);
                if(!tileWalkable(nt) || Math.Abs(nt.default_height_layer-ch)>16)continue;
                prev[nk]=cur;
                distMap[nk]=cd+1;
                q.Enqueue(nk);
            }
        }
        for(int i=0;i<producers.Count;i++) {
            var p=producers[i];
            int pSpan=MineralBuildingSpan(p.Type);
            int bestKey=-1, bestSteps=int.MaxValue;
            for(int px=p.X-1;px<=p.X+pSpan;px++) {
                for(int py=p.Y-1;py<=p.Y+pSpan;py++) {
                    if(px>=p.X && px<p.X+pSpan && py>=p.Y && py<p.Y+pSpan)continue;
                    if(px<minX || px>maxX || py<minY || py>maxY)continue;
                    int k=px*mapW+py;
                    int steps;
                    if(distMap.TryGetValue(k,out steps) && (steps<bestSteps || (steps==bestSteps && k<bestKey))) {
                        bestSteps=steps; bestKey=k;
                    }
                }
            }
            for(int trace=bestKey;trace>=0;) {
                MarkHaulCorridorBand(corridor,trace/mapW,trace%mapW,1);
                int next;
                trace=prev.TryGetValue(trace,out next) ? next : -1;
            }
        }
        return corridor;
    }
    private bool TryLayerServiceExteriorFallback(Plan plan,TeamEnclosure region,List<Building> own,List<Building> buildings,
        List<TeamEnclosure.CapacitySite> promises,HashSet<int> stockpileReserve,Func<int,int,bool> baseReserved,
        Func<int,int,bool> candidateAllowed,Func<int,int,int> externalCooldownUntil,ref int x,ref int y,int settlementClock=-1) {
        string name=plan.Building.Name;
        Building rearEnemy=null;
        if(home!=null && buildings!=null) {
            rearEnemy=buildings.Where(b=>b!=null && IsKeep(b.Type) && Opposes(b.Owner))
                .OrderBy(b=>SupportDistance(home.X,home.Y,b.X,b.Y)).ThenBy(b=>b.Owner).FirstOrDefault();
        }
        if(rearEnemy==null) rearEnemy=enemy;
        var plannedGateOutlets=CollectPlannedGateOutletTiles();
        int width=GameWorld.NativeWidth;
        Func<int,int,bool> exteriorReserved=(px,py)=>
            baseReserved(px,py) ||
            plannedGateOutlets.Contains(px*width+py);
        var tileCache=new Dictionary<int,E.LogicDebugInfo>();
        Func<int,int,E.LogicDebugInfo> cachedRead=(px,py)=>{
            if(!GameWorld.ContainsCoordinate(px,py))return new E.LogicDebugInfo();
            int key=px*GameWorld.NativeWidth+py;
            E.LogicDebugInfo cached;
            if(!tileCache.TryGetValue(key,out cached))tileCache[key]=cached=layerTerrain(px,py);
            return cached;
        };
        int keepHeight=home!=null ? cachedRead(home.X,home.Y).default_height_layer : 0;
        var routePlan=shared!=null && ringStage>=2 ? shared : InnerLayer;
        // Always root routes at the acting keep (never an ally-only component), and keep
        // the wide 68-tile survey eligible even if the narrow 12-tile survey finds no route.
        var localRoutes=ActingKeepRoutes(routePlan,buildings,cachedRead,12);
        HashSet<int> wideRoutes=null;
        bool wideComputed=false;
        Func<HashSet<int>> getWideRoutes=()=>{
            if(!wideComputed) {
                wideComputed=true;
                wideRoutes=ActingKeepRoutes(routePlan,buildings,cachedRead,68);
            }
            return wideRoutes;
        };
        if(localRoutes==null && getWideRoutes()==null)return false;
        // Exact flat-terrace pass for four-quadrant 10x10 recruiting buildings
        // (StoneBarracks 87, MercenaryPost 86, BedouinStockade 79) on narrow Tier-2 bands and rocky shelves:
        // verifies DE 2.8.2 true 10x10 [cx-2..cx+7, cy-2..cy+7] native footprint (rocks/shrubs/trees/
        // elevation<=200/organism/slope), clearance from planned curtain sites, gate outlets, stair pads,
        // active quarry/ox-tether/iron-mine -> stockpile haul lanes (3-tile-wide straight + BFS corridor),
        // Stockpile #2, minerals/roads/moat, and native enemy-proximity rules (15t/20t).
        bool isBarracks=IsFourQuadBarracks(plan.Type);
        var barracksWallClearance=CollectPlannedCurtainClearanceTiles();
        var mineralHaulCorridors=isBarracks ? CollectMineralHaulCorridorTiles(own,buildings,cachedRead) : null;
        Func<int,int,bool> barracksTileBlocked=(px,py)=>
            barracksWallClearance.Contains(px*width+py) ||
            plannedGateOutlets.Contains(px*width+py) ||
            (mineralHaulCorridors!=null && mineralHaulCorridors.Contains(px*width+py)) ||
            shared!=null && shared.IsDividerExclusion(px,py) ||
            previousPerimeters!=null && previousPerimeters.Any(p=>p.IsDividerExclusion(px,py)) ||
            FrontierMineralReserved(plan.Type,px,py) ||
            FrontierResourceReserved(px,py) ||
            FrontierMoatGroundReserved(px,py) ||
            stockpileReserve.Contains(px*GameWorld.NativeWidth+py) ||
            TileBlockedByInFlightSettlement(px,py);
        var exactGeoRejected=new HashSet<int>();
        Func<IEnumerable<TeamEnclosure.CapacitySite>,HashSet<int>,bool,int,int,bool,int,int[],bool> pick=(pool,routesFilter,checkElevation,envRadius,resRadius,barracksMode,maxRearTier,chosen)=>{
            if(routesFilter==null || routesFilter.Count==0)return false;
            int rtMin=-2,rtMax=2;
            if(barracksMode)FourQuadBarracksBounds(plan.Type,out rtMin,out rtMax);
            int mapW=GameWorld.NativeWidth;
            foreach(var slot in pool) {
                int sx=slot.X,sy=slot.Y;
                if(!GameWorld.ContainsCoordinate(sx,sy) || IsLayerSiteRejected(name,sx,sy) || IsSettlementSiteRejected(plan.Type,sx,sy,settlementClock))continue;
                if(barracksMode && maxRearTier<2 && home!=null && rearEnemy!=null &&
                    ExteriorBarracksRearTier(sx,sy,home.X,home.Y,rearEnemy.X,rearEnemy.Y)>maxRearTier)continue;
                if(externalCooldownUntil!=null && externalCooldownUntil(sx,sy)>0)continue;
                if(!ServiceFootprintTouchesRoute(sx,sy,routesFilter,rtMin,rtMax))continue;
                int cellKey=sx*mapW+sy;
                if(exactGeoRejected.Contains(cellKey))continue;
                if(checkElevation && home!=null && Math.Abs(cachedRead(sx,sy).default_height_layer-keepHeight)>16)continue;
                if(promises.Any(p=>p.Purpose!=name && p.Purpose!="core reserve" && Math.Abs(p.X-sx)<7 && Math.Abs(p.Y-sy)<7)) { exactGeoRejected.Add(cellKey); continue; }
                if(layerServiceAttempts!=null && layerServiceAttempts.Any(a=>Math.Abs(a.X-sx)<7 && Math.Abs(a.Y-sy)<7)) { exactGeoRejected.Add(cellKey); continue; }
                if(FootprintOverlapsInFlightSettlement(plan.Type,sx,sy)) { exactGeoRejected.Add(cellKey); continue; }
                if(Reserved(sx,sy) || reservedOuter!=null && reservedOuter.Reserved(sx,sy) || FrontierMineralReserved(plan.Type,sx,sy))continue;
                if(home!=null && !WithinKeepEstate(home,buildings,sx,sy)) { exactGeoRejected.Add(cellKey); continue; }
                if(StockpileExpansionBlocked(plan.Type,sx,sy,buildings,stockpileReserve)) { exactGeoRejected.Add(cellKey); continue; }
                if(FootprintHitsPlannedStairPad(plan.Type,sx,sy)) { exactGeoRejected.Add(cellKey); continue; }
                if(barracksMode) {
                    if(!FourQuadBarracksFootprintValid(plan.Type,sx,sy,cachedRead,rtMin,rtMax)) { exactGeoRejected.Add(cellKey); continue; }
                    bool bClear=true;
                    for(int dx=rtMin;dx<=rtMax && bClear;dx++)
                        for(int dy=rtMin;dy<=rtMax;dy++)
                            if(exteriorReserved(sx+dx,sy+dy) || barracksTileBlocked(sx+dx,sy+dy)) { bClear=false; break; }
                    if(!bClear)continue;
                    if(AlliedRing1ServiceBlocked(plan.Type,sx,sy,buildings,cachedRead)) { exactGeoRejected.Add(cellKey); continue; }
                    string reason;
                    if(!CastleServicePolicy.ClearCursor(sx,sy,cachedRead,exteriorReserved,envRadius,resRadius,out reason))continue;
                } else {
                    if(AlliedRing1ServiceBlocked(plan.Type,sx,sy,buildings,cachedRead)) { exactGeoRejected.Add(cellKey); continue; }
                    string reason;
                    if(!CastleServicePolicy.ClearCursor(sx,sy,cachedRead,exteriorReserved,envRadius,resRadius,out reason))continue;
                    if(!CastleServicePolicy.FlatServiceFootprint(sx,sy,cachedRead)) { exactGeoRejected.Add(cellKey); continue; }
                }
                string estateWhy;
                if(home!=null && !EstatePlacement(plan,own,buildings,sx,sy,cachedRead(sx,sy),out estateWhy,barracksMode)) { exactGeoRejected.Add(cellKey); continue; }
                if(candidateAllowed!=null && !candidateAllowed(sx,sy)) { exactGeoRejected.Add(cellKey); continue; }
                chosen[0]=sx;chosen[1]=sy;
                return true;
            }
            return false;
        };
        var barracksFoes=observedAllEnemyUnits ?? observedEnemyTroops;
        Func<IEnumerable<TeamEnclosure.CapacitySite>,HashSet<int>,int,int,int,int[],bool> pickExactBarracks=(pool,routesFilter,minOff,maxOff,maxRearTier,chosen)=>{
            if(routesFilter==null || routesFilter.Count==0)return false;
            int mapW=GameWorld.NativeWidth;
            foreach(var slot in pool) {
                int sx=slot.X,sy=slot.Y;
                if(!GameWorld.ContainsCoordinate(sx,sy) || IsLayerSiteRejected(name,sx,sy) || IsSettlementSiteRejected(plan.Type,sx,sy,settlementClock))continue;
                if(maxRearTier<2 && home!=null && rearEnemy!=null &&
                    ExteriorBarracksRearTier(sx,sy,home.X,home.Y,rearEnemy.X,rearEnemy.Y)>maxRearTier)continue;
                if(externalCooldownUntil!=null && externalCooldownUntil(sx,sy)>0)continue;
                if(!ServiceFootprintTouchesRoute(sx,sy,routesFilter,minOff,maxOff))continue;
                int cellKey=sx*mapW+sy;
                if(exactGeoRejected.Contains(cellKey))continue;
                if(promises.Any(p=>p.Purpose!=name && p.Purpose!="core reserve" && Math.Abs(p.X-sx)<7 && Math.Abs(p.Y-sy)<7)) { exactGeoRejected.Add(cellKey); continue; }
                if(layerServiceAttempts!=null && layerServiceAttempts.Any(a=>Math.Abs(a.X-sx)<7 && Math.Abs(a.Y-sy)<7)) { exactGeoRejected.Add(cellKey); continue; }
                if(FootprintOverlapsInFlightSettlement(plan.Type,sx,sy)) { exactGeoRejected.Add(cellKey); continue; }
                if(home!=null && !WithinKeepEstate(home,buildings,sx,sy)) { exactGeoRejected.Add(cellKey); continue; }
                if(StockpileExpansionBlocked(plan.Type,sx,sy,buildings,stockpileReserve)) { exactGeoRejected.Add(cellKey); continue; }
                if(FootprintHitsPlannedStairPad(plan.Type,sx,sy)) { exactGeoRejected.Add(cellKey); continue; }
                if(!FourQuadBarracksFootprintValid(plan.Type,sx,sy,cachedRead,minOff,maxOff)) { exactGeoRejected.Add(cellKey); continue; }
                bool fpClear=true;
                for(int dx=minOff;dx<=maxOff && fpClear;dx++) for(int dy=minOff;dy<=maxOff;dy++) {
                    if(barracksTileBlocked(sx+dx,sy+dy)) { fpClear=false; break; }
                }
                if(!fpClear) { exactGeoRejected.Add(cellKey); continue; }
                if(AlliedRing1ServiceBlocked(plan.Type,sx,sy,buildings,cachedRead)) { exactGeoRejected.Add(cellKey); continue; }
                if(barracksFoes!=null && barracksFoes.Count>0 &&
                    ClearanceHasEnemy(sx,sy,ClearancePolicy.MapperStoneBarracks,StoneBarracks,0,false,false,false,barracksFoes)) { exactGeoRejected.Add(cellKey); continue; }
                if(buildings!=null && buildings.Any(b=>b!=null && Opposes(b.Owner) && SupportDistance(b.X,b.Y,sx,sy)<=20)) { exactGeoRejected.Add(cellKey); continue; }
                string estateWhy;
                if(home!=null && !EstatePlacement(plan,own,buildings,sx,sy,cachedRead(sx,sy),out estateWhy,true)) { exactGeoRejected.Add(cellKey); continue; }
                if(candidateAllowed!=null && !candidateAllowed(sx,sy)) { exactGeoRejected.Add(cellKey); continue; }
                chosen[0]=sx;chosen[1]=sy;
                return true;
            }
            return false;
        };
        int[] chosenOut=new int[2];
        int bMinOff=CastleServicePolicy.StoneBarracksMinOffset,bMaxOff=CastleServicePolicy.StoneBarracksMaxOffset;
        if(isBarracks)FourQuadBarracksBounds(plan.Type,out bMinOff,out bMaxOff);
        // Priority 1: protected Tier 2 interior (outside the exhausted InnerLayer).
        // Tier 2 Capacity packs 7x7 pads between the inner and outer +/-3 wall reservations,
        // so match Capacity's 3-tile reservation clearance while keeping full 9x9 structure clearance
        // (and allow exact DE 2.8.2 10x10 StoneBarracks placement with 1-tile wall aisle inside narrow Tier 2 bands).
        if(shared!=null && shared!=region && ringStage>=2) {
            var tier2Pool=new List<TeamEnclosure.CapacitySite>();
            var seenT2=new HashSet<int>();
            Action<TeamEnclosure.CapacitySite> addT2=slot=>{
                if(GameWorld.ContainsCoordinate(slot.X,slot.Y) &&
                    shared.ContainsInterior(slot.X,slot.Y,4) && !region.ContainsInterior(slot.X,slot.Y,0) &&
                    seenT2.Add(slot.X*GameWorld.NativeWidth+slot.Y))
                    tier2Pool.Add(slot);
            };
            foreach(var p in LayerSlots(shared,buildings,2)) {
                addT2(p);
                addT2(new TeamEnclosure.CapacitySite{X=p.X+1,Y=p.Y+1,Purpose=p.Purpose,Size=p.Size});
                addT2(new TeamEnclosure.CapacitySite{X=p.X-1,Y=p.Y-1,Purpose=p.Purpose,Size=p.Size});
            }
            for(int d=12;d<=64;d+=2)for(int dx=-d;dx<=d;dx+=2)for(int dy=-d;dy<=d;dy+=2)
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d)
                    addT2(new TeamEnclosure.CapacitySite{X=home.X+dx,Y=home.Y+dy,Purpose="tier2 service fallback",Size=6});
            if(isBarracks && home!=null && rearEnemy!=null) {
                tier2Pool.Sort((a,b)=>{
                    int sa=ExteriorBarracksRearScore(a.X,a.Y,home.X,home.Y,rearEnemy.X,rearEnemy.Y);
                    int sb=ExteriorBarracksRearScore(b.X,b.Y,home.X,home.Y,rearEnemy.X,rearEnemy.Y);
                    int cmp=sa.CompareTo(sb);
                    if(cmp!=0)return cmp;
                    cmp=a.X.CompareTo(b.X);
                    return cmp!=0 ? cmp : a.Y.CompareTo(b.Y);
                });
            }
            if(pick(tier2Pool,localRoutes,true,4,3,isBarracks,2,chosenOut) ||
                pick(tier2Pool,getWideRoutes(),true,4,3,isBarracks,2,chosenOut) ||
                pick(tier2Pool,localRoutes,false,4,3,isBarracks,2,chosenOut) ||
                pick(tier2Pool,getWideRoutes(),false,4,3,isBarracks,2,chosenOut) ||
                (isBarracks && (
                    pickExactBarracks(tier2Pool,localRoutes,bMinOff,bMaxOff,2,chosenOut) ||
                    pickExactBarracks(tier2Pool,getWideRoutes(),bMinOff,bMaxOff,2,chosenOut)))) {
                x=chosenOut[0];y=chosenOut[1];
                return true;
            }
        }
        // Priority 2: validated keep-approach exterior site with a verified keep ground route.
        // Scan fast stride-4 rings around keep first, then dense stride-2 rings around owned services
        // (Mill/Bakery/Granary/Market/Stockpile/Armoury/Post) and keep, relaxing keep-elevation delta
        // and compact 7x7 envelope when ridge/terraced maps (e.g. Bow Ridge) exhaust roomy same-height pads.
        var exteriorPool=new List<TeamEnclosure.CapacitySite>();
        var seenExt=new HashSet<int>();
        Action<int,int> addExt=(px,py)=>{
            if(GameWorld.ContainsCoordinate(px,py) && !region.ContainsInterior(px,py,4) &&
                seenExt.Add(px*GameWorld.NativeWidth+py))
                exteriorPool.Add(new TeamEnclosure.CapacitySite{X=px,Y=py,Purpose="exterior service fallback",Size=6});
        };
        for(int d=8;d<=68;d+=4)for(int dx=-d;dx<=d;dx+=4)for(int dy=-d;dy<=d;dy+=4)
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d)addExt(home.X+dx,home.Y+dy);
        for(int d=10;d<=50;d+=4)for(int dx=-d;dx<=d;dx+=4)for(int dy=-d;dy<=d;dy+=4)
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d)addExt(home.X+dx,home.Y+dy);
        var serviceAnchors=own.Where(b=>b.Type==Granary || b.Type==Market || b.Type==Stockpile ||
            b.Type==Mill || b.Type==Bakery || b.Type==Armoury || b.Type==MercenaryPost)
            .OrderBy(b=>SupportDistance(home.X,home.Y,b.X,b.Y)).Take(12).ToList();
        foreach(var anchor in serviceAnchors) {
            for(int d=6;d<=28;d+=2)for(int dx=-d;dx<=d;dx+=2)for(int dy=-d;dy<=d;dy+=2)
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d && SupportDistance(home.X,home.Y,anchor.X+dx,anchor.Y+dy)<=68)
                    addExt(anchor.X+dx,anchor.Y+dy);
        }
        for(int d=8;d<=68;d+=2)for(int dx=-d;dx<=d;dx+=2)for(int dy=-d;dy<=d;dy+=2)
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d)addExt(home.X+dx,home.Y+dy);
        if(!isBarracks) {
            if(pick(exteriorPool,localRoutes,true,4,4,false,2,chosenOut) ||
                pick(exteriorPool,getWideRoutes(),true,4,4,false,2,chosenOut) ||
                pick(exteriorPool,localRoutes,false,4,4,false,2,chosenOut) ||
                pick(exteriorPool,getWideRoutes(),false,4,4,false,2,chosenOut) ||
                pick(exteriorPool,localRoutes,false,3,3,false,2,chosenOut) ||
                pick(exteriorPool,getWideRoutes(),false,3,3,false,2,chosenOut)) {
                x=chosenOut[0];y=chosenOut[1];
                return true;
            }
            return false;
        }
        var barracksAnchors=own.Where(b=>b.Type==Granary || b.Type==Market || b.Type==Stockpile ||
            b.Type==Mill || b.Type==Bakery || b.Type==Armoury || b.Type==MercenaryPost ||
            b.Type==BedouinStockade || b.Type==Hovel || b.Type==Woodcutter ||
            b.Type==Orchard || b.Type==WheatFarm || b.Type==DairyFarm)
            .OrderBy(b=>SupportDistance(home.X,home.Y,b.X,b.Y)).Take(20).ToList();
        var barracksPool=new List<TeamEnclosure.CapacitySite>();
        Action<int,int,int> addDense=(px,py,maxDist)=>{
            if(GameWorld.ContainsCoordinate(px,py) && !region.ContainsInterior(px,py,4) &&
                SupportDistance(home.X,home.Y,px,py)<=maxDist &&
                seenExt.Add(px*GameWorld.NativeWidth+py))
                barracksPool.Add(new TeamEnclosure.CapacitySite{X=px,Y=py,Purpose="barracks dense fallback",Size=6});
        };
        foreach(var anchor in barracksAnchors) {
            for(int d=5;d<=18;d++)for(int dx=-d;dx<=d;dx++)for(int dy=-d;dy<=d;dy++)
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d)addDense(anchor.X+dx,anchor.Y+dy,68);
            for(int d=20;d<=32;d+=2)for(int dx=-d;dx<=d;dx+=2)for(int dy=-d;dy<=d;dy+=2)
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d)addDense(anchor.X+dx,anchor.Y+dy,68);
        }
        for(int d=8;d<=44;d++)for(int dx=-d;dx<=d;dx++)for(int dy=-d;dy<=d;dy++)
            if(Math.Max(Math.Abs(dx),Math.Abs(dy))==d)addDense(home.X+dx,home.Y+dy,68);
        if(home!=null && rearEnemy!=null) {
            Comparison<TeamEnclosure.CapacitySite> rearCmp=(a,b)=>{
                int sa=ExteriorBarracksRearScore(a.X,a.Y,home.X,home.Y,rearEnemy.X,rearEnemy.Y);
                int sb=ExteriorBarracksRearScore(b.X,b.Y,home.X,home.Y,rearEnemy.X,rearEnemy.Y);
                int cmp=sa.CompareTo(sb);
                if(cmp!=0)return cmp;
                cmp=a.X.CompareTo(b.X);
                return cmp!=0 ? cmp : a.Y.CompareTo(b.Y);
            };
            exteriorPool.Sort(rearCmp);
            barracksPool.Sort(rearCmp);
        }
        Func<int,bool> tryPriority2BarracksTier=tierCap=>
            pick(exteriorPool,localRoutes,true,4,4,true,tierCap,chosenOut) ||
            pick(exteriorPool,getWideRoutes(),true,4,4,true,tierCap,chosenOut) ||
            pick(exteriorPool,localRoutes,false,4,4,true,tierCap,chosenOut) ||
            pick(exteriorPool,getWideRoutes(),false,4,4,true,tierCap,chosenOut) ||
            pick(exteriorPool,localRoutes,false,3,3,true,tierCap,chosenOut) ||
            pick(exteriorPool,getWideRoutes(),false,3,3,true,tierCap,chosenOut) ||
            pick(barracksPool,localRoutes,false,3,3,true,tierCap,chosenOut) ||
            pick(barracksPool,getWideRoutes(),false,3,3,true,tierCap,chosenOut) ||
            pickExactBarracks(exteriorPool,localRoutes,bMinOff,bMaxOff,tierCap,chosenOut) ||
            pickExactBarracks(barracksPool,localRoutes,bMinOff,bMaxOff,tierCap,chosenOut) ||
            pickExactBarracks(exteriorPool,getWideRoutes(),bMinOff,bMaxOff,tierCap,chosenOut) ||
            pickExactBarracks(barracksPool,getWideRoutes(),bMinOff,bMaxOff,tierCap,chosenOut);
        // Rear-protected 10x10 exterior fallback: strongly prefer Rear hemisphere (Tier 0) behind
        // own keep & Ring 1 away from enemy keep, then Flank (Tier 1), reserving Front (Tier 2) as last resort.
        if(tryPriority2BarracksTier(0) || tryPriority2BarracksTier(1)) {
            x=chosenOut[0];y=chosenOut[1];
            return true;
        }
        // Priority 3 (Rocky keep estate flat-valley fallback — e.g. Bow Ridge):
        // When the keep plateau has zero flat 10x10 [-2..+7] StoneBarracks/MercenaryPost/BedouinStockade pads inside Ring 1
        // or within the default d<=68 rear/flank exterior search, spiral outward deterministically across reachable
        // exterior flat valley terrain (preferring rear -> flank -> front) while honoring minerals, resource roads,
        // ally Ring 1, and enemy safety.
        int bestValleyTier=3, bestValleyScore=int.MaxValue, bestValleyDist=int.MaxValue;
        int bestValleyX=-1, bestValleyY=-1;
        var valleyRoutes=ActingKeepRoutes(routePlan,buildings,cachedRead,85);
        if(valleyRoutes!=null && valleyRoutes.Count>0) {
            int vMin=bMinOff, vMax=bMaxOff;
            int mapW=GameWorld.NativeWidth;
            var valleySingle=new TeamEnclosure.CapacitySite[1];
            Func<int,int,int,bool> valleyCornerOk=(px,py,expectedH)=>{
                if(barracksTileBlocked(px,py))return false;
                var ct=cachedRead(px,py);
                return ct.structure_layer==0 && ct.path_connection_layer>0 && !TeamEnclosure.Wall(ct) &&
                    ct.occupancy_layer==0 && ct.organism_layer==0 &&
                    ct.height_layer==ct.default_height_layer &&
                    ct.default_height_layer<=CastleServicePolicy.MaxNativeServiceElevation &&
                    (expectedH<0 || ct.default_height_layer==expectedH) &&
                    ct.town_iron==0 && ct.town_stone_value==0 &&
                    (ct.logic_layer & CastleServicePolicy.UnbuildableServiceLogic)==0;
            };
            int valleyProbes=0;
            const int maxValleyProbes=2000;
            for(int d=8;d<=112 && valleyProbes<maxValleyProbes;d++) {
                if(bestValleyTier==0 && d>bestValleyDist+10)break;
                for(int dx=-d;dx<=d && valleyProbes<maxValleyProbes;dx++) {
                    int dyStep=Math.Abs(dx)==d ? 1 : d*2;
                    for(int dy=-d;dy<=d && valleyProbes<maxValleyProbes;dy+=dyStep) {
                        int sx=home.X+dx, sy=home.Y+dy;
                        if(sx+vMin<0 || sy+vMin<0 || sx+vMax>=mapW || sy+vMax>=mapW)continue;
                        int candTier=(home!=null && rearEnemy!=null) ? ExteriorBarracksRearTier(sx,sy,home.X,home.Y,rearEnemy.X,rearEnemy.Y) : 0;
                        if(candTier>bestValleyTier)continue;
                        if(exactGeoRejected.Contains(sx*mapW+sy))continue;
                        if(region.ContainsInterior(sx,sy,4))continue;
                        if(shared!=null && shared.ContainsInterior(sx,sy,0))continue;
                        if(!valleyRoutes.Contains(sx*mapW+sy))continue;
                        if(!valleyCornerOk(sx,sy,-1))continue;
                        int baseH=cachedRead(sx,sy).default_height_layer;
                        if(!valleyCornerOk(sx+vMin,sy+vMin,baseH) || !valleyCornerOk(sx+vMax,sy+vMin,baseH) ||
                            !valleyCornerOk(sx+vMin,sy+vMax,baseH) || !valleyCornerOk(sx+vMax,sy+vMax,baseH))continue;
                        valleyProbes++;
                        valleySingle[0]=new TeamEnclosure.CapacitySite{X=sx,Y=sy,Purpose="valley barracks fallback",Size=10};
                        if(pickExactBarracks(valleySingle,valleyRoutes,vMin,vMax,2,chosenOut)) {
                            int candScore=(home!=null && rearEnemy!=null) ? ExteriorBarracksRearScore(sx,sy,home.X,home.Y,rearEnemy.X,rearEnemy.Y) : d*10;
                            if(candTier<bestValleyTier || (candTier==bestValleyTier &&
                                (candScore<bestValleyScore || candScore==bestValleyScore && (sx<bestValleyX || sx==bestValleyX && sy<bestValleyY)))) {
                                bestValleyTier=candTier;
                                bestValleyScore=candScore;
                                bestValleyDist=d;
                                bestValleyX=chosenOut[0];
                                bestValleyY=chosenOut[1];
                            }
                        }
                    }
                }
            }
        }
        if(bestValleyTier<=1) {
            x=bestValleyX;y=bestValleyY;
            return true;
        }
        if(tryPriority2BarracksTier(2)) {
            x=chosenOut[0];y=chosenOut[1];
            return true;
        }
        if(bestValleyTier==2 && bestValleyX>=0) {
            x=bestValleyX;y=bestValleyY;
            return true;
        }
        return false;
    }
    private bool FindLayerHousingSite(TeamEnclosure.CapacitySite[] protectedPads,HashSet<int> stockpileReserve,
        List<Building> buildings,ref int x,ref int y) {
        // Housing remains useful before the estate can reinforce the curtain.
        // Try nearby ordinary land without taking a promised service pad or reserved stockpile pad.
        // Pass 0: roomy 9x9 envelope (radius 8..40, stride 4), preferring strict own Voronoi half first.
        // Pass 1: compact 5x5 envelope (radius 8..56, stride 2) with allied-shared estate fallback for
        //         cramped 2v2 / shared-union maps (e.g. MP-Two Falls S1).
        var read=layerTerrain ?? Terrain;
        if(home==null || read==null)return false;
        Func<int,int,bool> isHovelReserved=(tx,ty)=>
            Reserved(tx,ty) ||
            reservedOuter!=null && reservedOuter.Reserved(tx,ty) ||
            shared!=null && shared.IsDividerExclusion(tx,ty) ||
            previousPerimeters!=null && previousPerimeters.Any(p=>p.IsDividerExclusion(tx,ty)) ||
            FrontierMineralReserved(Hovel,tx,ty) ||
            FrontierMoatGroundReserved(tx,ty) ||
            stockpileReserve!=null && stockpileReserve.Contains(tx*GameWorld.NativeWidth+ty) ||
            TileBlockedByInFlightSettlement(tx,ty);
        for(int pass=0;pass<2;pass++) {
            int maxR=pass==0 ? 40 : 56;
            int step=pass==0 ? 4 : 2;
            int envR=pass==0 ? 4 : 2;
            int resR=pass==0 ? 4 : 2;
            var ownHalf=new List<int[]>();
            var sharedAlly=new List<int[]>();
            for(int radius=8;radius<=maxR;radius+=step) {
                for(int dx=-radius;dx<=radius;dx+=step) {
                    for(int dy=-radius;dy<=radius;dy+=step) {
                        if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=radius)continue;
                        int px=home.X+dx,py=home.Y+dy;
                        if(!GameWorld.ContainsCoordinate(px,py))continue;
                        if(protectedPads!=null && protectedPads.Any(p=>Math.Abs(p.X-px)<7 && Math.Abs(p.Y-py)<7))continue;
                        if(StockpileExpansionBlocked(Hovel,px,py,buildings,stockpileReserve))continue;
                        if(FootprintHitsPlannedStairPad(Hovel,px,py))continue;
                        if(FootprintOverlapsInFlightSettlement(Hovel,px,py))continue;
                        if(IsSettlementSiteRejected(Hovel,px,py))continue;
                        if(!WithinKeepEstate(home,buildings,px,py))continue;
                        if(AlliedRing1ServiceBlocked(Hovel,px,py,buildings,read))continue;
                        string reason;
                        if(!CastleServicePolicy.ClearCursor(px,py,read,isHovelReserved,envR,resR,out reason) ||
                            !EstateApproach(px,py,home.X,home.Y))continue;
                        bool strictOwn=WithinKeepEstate(home,buildings,px,py,null);
                        var bucket=strictOwn ? ownHalf : sharedAlly;
                        bucket.Add(new[]{px,py});
                        if(ownHalf.Count==4) {
                            var best=ownHalf[Count(trials,Hovel)%ownHalf.Count];
                            x=best[0];y=best[1];
                            return true;
                        }
                    }
                }
            }
            var chosen=ownHalf.Count>0 ? ownHalf : sharedAlly;
            if(chosen.Count>0) {
                var pickSite=chosen[Count(trials,Hovel)%chosen.Count];
                x=pickSite[0];y=pickSite[1];
                return true;
            }
        }
        return false;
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
            var gate=FindStandingGateForSite(p,buildings);
            int dx=IsEastWestGateMapper(p.Mapper)?1:0,dy=IsEastWestGateMapper(p.Mapper)?0:1;
            var samples=Enumerable.Range(-7,15).Select(d=>{int x=p.X+d*dx,y=p.Y+d*dy;var t=Terrain(x,y);return new{x,y,d,reached=routes.Contains(x*GameWorld.NativeWidth+y),structure=t.structure_layer,connection=t.path_connection_layer,linkage=t.path_linkage_layer,height=t.height_layer,ground=t.default_height_layer,wall=t.wall_gfx_layer};}).ToArray();
            return new{mapper=p.Mapper,cursorX=p.X,cursorY=p.Y,gateId=gate==null?0:gate.Id,originX=gate==null?0:gate.X,originY=gate==null?0:gate.Y,closed=gate!=null && closedWorkerGates.ContainsKey(gate.Id),negativeOutlet=samples.First().reached,positiveOutlet=samples.Last().reached,reason=gate==null?"native gate missing":closedWorkerGates.ContainsKey(gate.Id)?"known closed gate":samples.First().reached && samples.Last().reached?"both outlets reached":"inspect observed outlet tiles/linkage",samples};
        }).ToArray();
        string reason;bool functional=plan.LayerFunctional(buildings,Terrain,closedWorkerGates.Keys,out reason);
        string optionalReason;bool access=plan.LayerAccessReady(buildings,Terrain,closedWorkerGates.Keys,out optionalReason);
        castleLayerChanges.Add(new{tick,seat,tier,purpose,functional,optionalReason,routeDiagnostics,gateDiagnostics,
            garrisons=BuildTowerGarrisonSnapshot(buildings,army,Terrain),gap=!plan.LayerSealed(buildings,Terrain),access,reason,planned=plan.Sites.Count,
            standing=plan.Sites.Count(p=>p.Mapper==WallMapper?StandingWall(Terrain(p.X,p.Y)) || buildings.Any(b=>b.Id==Terrain(p.X,p.Y).structure_layer && plan.Keeps.Any(k=>k.Owner==b.Owner) && (TeamEnclosure.Tower(b.Type) || TeamEnclosure.Gate(b.Type))):p.Mapper==StairMapper?TeamEnclosure.Stair(Terrain(p.X,p.Y)):buildings.Any(b=>plan.Keeps.Any(k=>k.Owner==b.Owner) && (p.Mapper==LookoutTowerMapper?b.Type==LookoutTower:p.Mapper==SquareTowerMapper?b.Type==SquareTower:TeamEnclosure.Gate(b.Type)) && SupportDistance(b.X,b.Y,p.X,p.Y)<=3)),
            capacity=LayerSlots(plan,buildings,tier==1?1:2).Select(p=>new{p.Purpose,p.X,p.Y,p.Size,observed=LayerCapacityObserved(p,buildings)}).ToArray(),sites=plan.Sites.Select(p=>new[]{p.Mapper,p.X,p.Y,p.EndX,p.EndY}).ToArray()});
    }
    internal sealed class TowerGarrisonSnapshotEntry {
        public int Id,X,Y,crossbows,archers,staffedMounts;
    }
    internal TowerGarrisonSnapshotEntry[] BuildTowerGarrisonSnapshot(List<Building> buildings,List<Soldier> army,Func<int,int,E.LogicDebugInfo> read=null) {
        return buildings.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type)).Select(b=>new TowerGarrisonSnapshotEntry {
            Id=b.Id,X=b.X,Y=b.Y,
            crossbows=army.Count(u=>u.Owner==seat && u.Type==Crossbowman && (read==null ? Terrain(u.X,u.Y).structure_layer==b.Id : read(u.X,u.Y).structure_layer==b.Id)),
            archers=army.Count(u=>u.Owner==seat && IsEarlyTowerArcher(u) && (read==null ? Terrain(u.X,u.Y).structure_layer==b.Id : read(u.X,u.Y).structure_layer==b.Id)),
            staffedMounts=army.Count(u=>u.Owner==seat && IsDefensiveTowerMount(u.Type) && mannedMounts!=null && mannedMounts.Contains(u.Serial) && (read==null ? Terrain(u.X,u.Y).structure_layer==b.Id : read(u.X,u.Y).structure_layer==b.Id))
        }).ToArray();
    }
    internal bool HasSurplusTowerGarrisonReserve(List<Building> towers,List<Soldier> army,Func<int,int,E.LogicDebugInfo> read=null) {
        if(towers.Any(b=>army.Count(u=>u.Owner==seat && IsTowerGarrisonShooter(u) && (read==null ? Terrain(u.X,u.Y).structure_layer==b.Id : read(u.X,u.Y).structure_layer==b.Id))<3))return false;
        int freeReserve=army.Count(u=>u.Owner==seat && IsTowerGarrisonShooter(u) &&
            (frontierHomeGuard==null || !frontierHomeGuard.Contains(u.Serial)) &&
            (frontierColumn==null || !frontierColumn.Contains(u.Serial)) &&
            (reliefParty==null || !reliefParty.Contains(u.Serial)) &&
            (reliefHomeGuard==null || !reliefHomeGuard.Contains(u.Serial)) &&
            !FrontierSupportReserved(u) &&
            !towers.Any(b=>read==null ? Terrain(u.X,u.Y).structure_layer==b.Id : read(u.X,u.Y).structure_layer==b.Id));
        return freeReserve>=3;
    }
    private static bool IsTowerGarrisonShooter(Soldier u) {
        return u.Type==Crossbowman || u.Type==Archer || u.Type==Bow;
    }
    private static bool IsEarlyTowerArcher(Soldier u) {
        return u.Type==Archer || u.Type==Bow;
    }
    private bool LayerStaff(int tick,List<Soldier> troops,List<Soldier> foes,List<Building> sites) {
        if(frontierName==null || peaceActive || activeOrder!=null || drawing!=null || tick<nextLayerStaff ||
            home==null || foes.Any(u=>u.Distance(home.X,home.Y)<65) ||
            allyDefenses!=null && allyDefenses.Values.Any(a=>a.Helping))return false;
        var read=castleTerrain ?? layerTerrain ?? Terrain;
        var towers=sites.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) && CastleHasStairs(b)).ToList();
        if(towers.Count==0)return false;
        var posted=new HashSet<uint>(troops.Where(u=>towers.Any(b=>read(u.X,u.Y).structure_layer==b.Id)).Select(u=>u.Serial));
        Func<Soldier,bool> unreserved=u=>u.Owner==seat && IsTowerGarrisonShooter(u) && !posted.Contains(u.Serial) &&
            (reliefParty==null || !reliefParty.Contains(u.Serial)) &&
            (reliefHomeGuard==null || !reliefHomeGuard.Contains(u.Serial)) &&
            !FrontierSupportReserved(u) &&
            (frontierColumn==null || !frontierColumn.Contains(u.Serial)) &&
            (castlePosting==null || !castlePosting.Contains(u.Serial)) &&
            (castleFlank==null || !castleFlank.Contains(u.Serial)) &&
            !ClearancePartyReserved(u);
        var free=troops.Where(u=>unreserved(u) && (frontierHomeGuard==null || !frontierHomeGuard.Contains(u.Serial)))
            .OrderBy(u=>u.Type==Crossbowman?0:u.Type==Archer?1:2).ThenBy(u=>u.Serial).ToList();
        // Immediately after war bell (or when climbable towers stand completely empty),
        // also allow recruiting surplus keep-guard ARCHER (12g)/ARAB_BOW/XBOWMAN while keeping >= 2 at the keep.
        var guardShooters=troops.Where(u=>unreserved(u) && frontierHomeGuard!=null && frontierHomeGuard.Contains(u.Serial))
            .OrderBy(u=>u.Type==Crossbowman?0:u.Type==Archer?1:2).ThenBy(u=>u.Serial).ToList();
        var guardSurplus=guardShooters.Count>2 ? guardShooters.Take(guardShooters.Count-2).ToList() : new List<Soldier>();
        var allReady=free.Concat(guardSurplus)
            .OrderBy(u=>u.Type==Crossbowman?0:u.Type==Archer?1:2).ThenBy(u=>u.Serial).ToList();
        bool postBellRush=peaceEndTick>0 && tick>=peaceEndTick && tick-peaceEndTick<=1800;
        int cadence=postBellRush ? 300 : 1800;
        foreach(var tower in towers.OrderBy(b=>b.Id)) {
            if(IsResourceOutpostTower(tower) && foes!=null && foes.Any(u=>Opposes(u.Owner) && (FieldSoldier(u) || Siege(u.Type)) && u.Distance(tower.X+1,tower.Y+1)<12))
                continue;
            var roof=troops.Where(u=>u.Owner==seat && IsTowerGarrisonShooter(u) && read(u.X,u.Y).structure_layer==tower.Id).ToList();
            int desired=tower.Type==LookoutTower ? 3 : 6;
            int maxCap=tower.Type==LookoutTower ? 5 : 18;
            var pool=roof.Count<3 ? allReady : free;
            if(roof.Count<desired && pool.Count>0) {
                var squad=pool.Take(desired-roof.Count).ToList();
                if(frontierHomeGuard!=null)foreach(var u in squad)frontierHomeGuard.Remove(u.Serial);
                Order(tick,"Castle layer garrison",squad,tower.X+1,tower.Y+1,new int[0]);
                nextLayerStaff=tick+(roof.Count==0 ? Math.Min(cadence,600) : cadence);
                return true;
            }
            // Progressively rotate early ARCHER (12g) / ARAB_BOW to XBOWMAN (20g) one shooter at a time,
            // always keeping at least three actual occupants on the tower roof.
            var freeXbows=allReady.Where(u=>u.Type==Crossbowman).ToList();
            if(roof.Count>=3 && roof.Count(u=>u.Type==Crossbowman)<desired && freeXbows.Count>0 && roof.Any(IsEarlyTowerArcher)) {
                if(roof.Count>=maxCap && roof.Count>3) {
                    Order(tick,"Castle layer upgrade reserve",roof.Where(IsEarlyTowerArcher).OrderBy(u=>u.Type==Bow?0:1).ThenBy(u=>u.Serial).Take(1),home.X+3,home.Y+3,new int[0]);
                } else {
                    var upgrade=freeXbows.Take(1).ToList();
                    if(frontierHomeGuard!=null)foreach(var u in upgrade)frontierHomeGuard.Remove(u.Serial);
                    Order(tick,"Castle layer upgrade",upgrade,tower.X+1,tower.Y+1,new int[0]);
                }
                nextLayerStaff=tick+cadence;
                return true;
            }
            if(roof.Count>desired && roof.Count(u=>u.Type==Crossbowman)>=3 && roof.Any(IsEarlyTowerArcher)) {
                Order(tick,"Castle layer upgrade reserve",roof.Where(IsEarlyTowerArcher).OrderBy(u=>u.Type==Bow?0:1).ThenBy(u=>u.Serial).Take(1),home.X+3,home.Y+3,new int[0]);
                nextLayerStaff=tick+cadence;
                return true;
            }
        }
        return false;
    }
    private int LayerWidthBudget(List<Building> buildings) {
        var cells=new HashSet<int>();
        var read=castleTerrain ?? layerTerrain ?? Terrain;
        foreach(var plan in previousPerimeters.Concat(new[]{shared})) {
            if(plan==null)continue;
            if(plan.HasPlannedWallBelt && plan.BeltInfo!=null) {
                foreach(var s in plan.BeltInfo.Course2Sites)
                    if(!OwnWall(read(s.X,s.Y),seat))cells.Add(s.X*GameWorld.NativeWidth+s.Y);
                foreach(var s in plan.BeltInfo.Course3Sites)
                    if(!OwnWall(read(s.X,s.Y),seat))cells.Add(s.X*GameWorld.NativeWidth+s.Y);
                foreach(var s in plan.BeltInfo.CrenelSites)
                    if(!OwnCrenel(read(s.X,s.Y),seat))cells.Add(s.X*GameWorld.NativeWidth+s.Y);
                continue;
            }
            foreach(var wall in plan.Sites.Where(p=>p.Mapper==WallMapper && !p.TowerAccess)) {
                // Inward wall thickening: preserve zero-gap flush moat alignment on the outer wall face.
                int ix=-Math.Sign(wall.X-home.X-3),iy=-Math.Sign(wall.Y-home.Y-3);
                bool vertical=plan.Sites.Any(p=>p.Mapper==WallMapper && p.X==wall.X && p.Y==wall.Y+1);
                if(vertical)iy=0;else ix=0;
                for(int depth=1;depth<3;depth++) {int x=wall.X+depth*ix,y=wall.Y+depth*iy;if(!OwnWall(read(x,y),seat) && WallCourseClear(x,y,buildings))cells.Add(x*GameWorld.NativeWidth+y);}
            }
        }
        return TeamEnclosure.HalfStoneCost(cells.Count);
    }
    private void LayerSurplusTowers(int tick,E.PlayStateReturnData* hud,List<Building> buildings) {
        if(frontierName==null || shared==null || ringStage!=2 || peaceActive || tick<nextLayerExtra || drawing!=null)return;
        nextLayerExtra=tick+4000;string reason;
        if(allyDefenses.Values.Any(a=>a.Helping) || tick<reliefUntil)return;
        if(!InnerLayerReady(buildings,out reason) || !shared.LayerAccessReady(buildings,Terrain,closedWorkerGates.Keys,out reason) || hud->resources[GoodStone]<180 || hud->gold<1500 || hud->total_food<80 || frontierThreat>0)return;
        var army=new Battlefield().Army().Where(u=>u.Owner==seat).ToList();
        var towers=buildings.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type)).ToList();
        if(!HasSurplusTowerGarrisonReserve(towers,army,Terrain))return;
        if(seat!=shared.Keeps.Min(k=>k.Owner))return;
        if(shared.Sites.Any(p=>p.Mapper==WallMapper && !p.TowerAccess && !StandingWall(Terrain(p.X,p.Y)) && Terrain(p.X,p.Y).structure_layer==0))return;
        if(hud->resources[GoodStone]<LayerWidthBudget(buildings)+82)return;
        if(shared.AddSurplusLookout(buildings,Terrain,layerCapacity.Values.SelectMany(p=>p),previousPerimeters)) {RefreshCurtain();if(wallPlanPath!=null && seat==shared.Keeps.Min(k=>k.Owner))PublishFrontierWall();LayerStatus(tick,"surplus lookout added on an uncovered reachable approach; garrison arrival still pending");}
    }
}
