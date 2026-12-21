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
    private OutpostRecipeStatus resourceOutpostStatus;
    private bool resourceOutpostFallback;
    private bool resourceOutpostManned;
    private int resourceOutpostLastBill;
    internal OutpostRecipeStatus ResourceOutpostStatus {get {return resourceOutpostStatus;}}

    private static bool FrontierResourceBuilding(Building b)
    {return b.Type==IronMine || b.Type==Quarry || b.Type==WheatFarm || b.Type==Orchard || b.Type==DairyFarm || b.Type==HopsFarm;}

    private bool FrontierResourceReserved(int x,int y)
    {return resourcePerimeter!=null && (resourcePerimeter.Reserved(x,y) || resourceRoads.Contains(x*800+y));}

    private static int ResourceSiteStoneCost(int mapper)
    {
        if(mapper==WallMapper || mapper==CrenelMapper)return 1;
        if(mapper==StairMapper)return 6;
        if(mapper==LookoutTowerMapper)return 10;
        if(mapper==SquareTowerMapper)return 35;
        if(mapper==RoundTowerMapper)return 40;
        if(mapper==LargeGateNorthSouthMapper || mapper==LargeGateEastWestMapper)return 20;
        return 10;
    }

    private int FrontierResourceStoneDemand
    {
        get {
            if(resourceCurtain==null)return 0;
            int walls=0, fixedStone=0;
            for(int i=0;i<resourceCurtain.Count;i++) {
                var s=resourceCurtain[i];
                if(s.Confirmed || s.Tries>=5)continue;
                if(s.Mapper==WallMapper || s.Mapper==CrenelMapper) walls++;
                else fixedStone+=ResourceSiteStoneCost(s.Mapper);
            }
            return TeamEnclosure.HalfStoneCost(walls)+fixedStone;
        }
    }

    private int ResourceArmyCashReserve(E.PlayStateReturnData* hud)
    {
        int reserve=Math.Max(1500,StoneCashReserve(peaceActive,hud->population,hud->total_food,frontierThreat));
        if(peaceActive && peaceEndClock>hud->game_time && peaceEndClock-hud->game_time<=9000)
            reserve=Math.Max(reserve,1500+hud->population*8);
        return reserve;
    }

    private bool ResourceDistrictAffordable(TeamEnclosure plan,E.PlayStateReturnData* hud,List<Building> own,bool supplied)
    {
        if(plan==null || hud==null)return false;
        int bill=plan.OutpostInfo!=null && plan.OutpostInfo.StoneBill>0
            ? plan.OutpostInfo.StoneBill
            : TeamEnclosure.ComputeOutpostStoneBill(plan.Sites);
        var blds=lastSurveyBuildings ?? own;
        bool ring2Sealed=IsRing2SealedForOutpost(blds,resourceTerrain);
        int effectiveThreat=Math.Max(threatCount,frontierThreat);
        return TeamEnclosure.CanAffordTierBOutpost(true,hud->gold,hud->total_food,hud->resources[GoodStone],
            bill,true,ring2Sealed,effectiveThreat);
    }

    private void ResourceSurveyResult(int tick,string status)
    {
        if(resourceSurveyStatus==status)return;
        resourceSurveyStatus=status;
        Log(tick,"Resource perimeter survey: "+status+".");
    }

    private bool IsBuildingProtectedByRings(Building b,List<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
    {
        if(b==null)return false;
        var rings=MoatAllRings();
        for(int i=0;i<rings.Count;i++) {
            var r=rings[i];
            if(r!=null && r.ContainsInterior(b.X,b.Y,0))return true;
        }
        return false;
    }

    private List<List<Building>> FindExposedRemoteResourceClusters(List<Building> own,List<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
    {
        var result=new List<List<Building>>();
        if(home==null || own==null || own.Count==0)return result;
        var remote=own.Where(b=>FrontierResourceBuilding(b) &&
                SupportDistance(b.X,b.Y,home.X,home.Y)>=TeamEnclosure.OutpostMinClusterDist &&
                SupportDistance(b.X,b.Y,home.X,home.Y)<=TeamEnclosure.OutpostMaxClusterDist &&
                !IsBuildingProtectedByRings(b,buildings,read))
            .OrderBy(b=>b.Id).ToList();
        if(remote.Count==0)return result;

        var seenKeys=new HashSet<string>();
        var rankedSeeds=remote
            .OrderByDescending(seed=>remote.Where(r=>SupportDistance(seed.X,seed.Y,r.X,r.Y)<=22)
                .Sum(r=>(r.Type==IronMine || r.Type==Quarry) ? 4 : 1))
            .ThenBy(seed=>SupportDistance(seed.X,seed.Y,home.X,home.Y))
            .ThenBy(seed=>seed.Id).ToList();
        foreach(var seed in rankedSeeds) {
            var cluster=remote.Where(r=>SupportDistance(seed.X,seed.Y,r.X,r.Y)<=22).OrderBy(r=>r.Id).ToList();
            if(cluster.Count<2 && !(cluster.Count==1 && (cluster[0].Type==IronMine || cluster[0].Type==Quarry)))continue;
            string key=String.Join(",",cluster.Select(b=>b.Id));
            if(seenKeys.Add(key)) result.Add(cluster);
        }
        return result;
    }

    private bool IsRing1SealedForOutpost(List<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
    {
        var r1=InnerLayer;
        if(r1==null)return false;
        var reader=read ?? resourceTerrain ?? layerTerrain ?? Terrain;
        return r1.LayerSealed(buildings,reader) || r1.IsClosed(buildings,reader);
    }

    private bool IsRing2SealedForOutpost(List<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
    {
        var r2=Ring2Layer;
        if(r2==null)return false;
        var reader=read ?? resourceTerrain ?? layerTerrain ?? Terrain;
        return r2.LayerSealed(buildings,reader) || r2.IsClosed(buildings,reader);
    }

    // The full team curtain may be waiting on distant terrain. A sealed Ring 1
    // (or paid firing post with stairs, gate and anchored cover) satisfies home readiness.
    private bool ResourceHomeReady(int tick,List<Building> buildings)
    {
        if(IsRing1SealedForOutpost(buildings,resourceTerrain))return true;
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

    private bool IsRemoteClusterContestedByClearance(int tick,List<Building> cluster,int cx,int cy,
        List<Soldier> foes,bool mutateClearance=true)
    {
        if(peaceActive)return false;
        var activeFoes=foes ?? observedAllEnemyUnits ?? observedEnemyTroops;
        if(mutateClearance) {
            bool contested=IsBuildSiteContestedByClearance(tick,cx,cy,SquareTowerMapper,SquareTower,activeFoes);
            if(cluster!=null) {
                for(int i=0;i<cluster.Count;i++) {
                    var b=cluster[i];
                    if(IsBuildSiteContestedByClearance(tick,b.X,b.Y,WallMapper,0,activeFoes)) contested=true;
                }
            }
            return contested;
        }
        // Read-only query (used by Tier A to check whether Tier B is currently blocked by Clearance FSM).
        if(ClearanceHasEnemy(cx,cy,SquareTowerMapper,SquareTower,0,false,false,true,activeFoes))return true;
        if(clearanceSectors!=null) {
            ClearanceSector sec;
            if(clearanceSectors.TryGetValue(ClearancePolicy.SectorKey(cx,cy),out sec) &&
                sec.Active && sec.State!=ClearanceState.Clear)
                return true;
        }
        if(cluster!=null) {
            for(int i=0;i<cluster.Count;i++) {
                var b=cluster[i];
                if(ClearanceHasEnemy(b.X,b.Y,WallMapper,0,0,false,false,true,activeFoes))return true;
                if(clearanceSectors!=null) {
                    ClearanceSector bsec;
                    if(clearanceSectors.TryGetValue(ClearancePolicy.SectorKey(b.X,b.Y),out bsec) &&
                        bsec.Active && bsec.State!=ClearanceState.Clear)
                        return true;
                }
            }
        }
        return false;
    }

    private bool IsResourceOutpostTower(Building tower)
    {
        if(resourcePerimeter==null || resourcePerimeter.Sites==null || tower==null ||
            tower.Owner!=seat || !TeamEnclosure.Tower(tower.Type))
            return false;
        return resourcePerimeter.Sites.Any(s=>CastleTowerMapper(s.Mapper) &&
            SupportDistance(s.X,s.Y,tower.X,tower.Y)<=4);
    }

    // Tier B graduation predicate: once the fortified outpost stands (haul gates + closed curtain +
    // >=2 qualifying towers [>=1 Square + >=1 Lookout or >=2 Lookouts] with climbable stairs), any planned
    // Square Tower Ballista is mounted & manned, and its towers are manned by ARCHER/ARAB_BOW/XBOWMAN,
    // release the Tier A patrol back to main army!
    private bool IsTierBOutpostStandingAndManned(List<Building> buildings,List<Soldier> ours,Func<int,int,E.LogicDebugInfo> read=null)
    {
        if(resourcePerimeter==null || resourcePerimeter.Sites==null || buildings==null || ours==null) {
            resourceOutpostManned=false;
            return false;
        }
        var reader=read ?? resourceTerrain ?? castleTerrain ?? layerTerrain ?? Terrain;
        if(!resourcePerimeter.IsClosed(buildings,reader)) {
            resourceOutpostManned=false;
            return false;
        }
        var plannedLookouts=resourcePerimeter.Sites.Where(s=>s.Mapper==LookoutTowerMapper).ToList();
        var plannedSquares=resourcePerimeter.Sites.Where(s=>s.Mapper==SquareTowerMapper).ToList();
        if(!TeamEnclosure.MeetsOutpostTowerMinimum(plannedLookouts.Count,plannedSquares.Count)) {
            resourceOutpostManned=false;
            return false;
        }
        var standingLookouts=new List<Building>();
        foreach(var pl in plannedLookouts) {
            var b=buildings.FirstOrDefault(t=>t.Owner==seat && t.Type==LookoutTower &&
                SupportDistance(t.X,t.Y,pl.X,pl.Y)<=4 && CastleHasStairs(t));
            if(b!=null && !standingLookouts.Any(x=>x.Id==b.Id)) standingLookouts.Add(b);
        }
        var standingSquares=new List<Building>();
        foreach(var ps in plannedSquares) {
            var b=buildings.FirstOrDefault(t=>t.Owner==seat && t.Type==SquareTower &&
                SupportDistance(t.X,t.Y,ps.X,ps.Y)<=4 && CastleHasStairs(t));
            if(b!=null && !standingSquares.Any(x=>x.Id==b.Id)) standingSquares.Add(b);
        }
        if(!TeamEnclosure.MeetsOutpostTowerMinimum(standingLookouts.Count,standingSquares.Count) ||
            (plannedSquares.Count>0 && standingSquares.Count<1)) {
            resourceOutpostManned=false;
            return false;
        }
        // Verify planned Square Tower Ballista is mounted and manned (2 engineers on/at ballista or recorded in mannedMounts).
        bool ballistaManned=plannedSquares.Count==0;
        foreach(var sq in standingSquares) {
            var mount=ours.FirstOrDefault(u=>u.Owner==seat && u.Type==MountedBallista &&
                (reader(u.X,u.Y).structure_layer==sq.Id || SupportDistance(u.X,u.Y,sq.X+3,sq.Y+3)<=3));
            if(mount!=null && ((mannedMounts!=null && mannedMounts.Contains(mount.Serial)) || CountEngineersAtBallista(ours,mount)>=2)) {
                ballistaManned=true;
                break;
            }
        }
        if(!ballistaManned) {
            resourceOutpostManned=false;
            return false;
        }
        // Verify outpost tower roofs are manned with ARCHER/ARAB_BOW/XBOWMAN.
        int totalRanged=0;
        var allOutpostTowers=standingLookouts.Concat(standingSquares).ToList();
        foreach(var tw in allOutpostTowers) {
            int onRoof=ours.Count(u=>u.Owner==seat && IsTowerGarrisonShooter(u) &&
                (reader(u.X,u.Y).structure_layer==tw.Id || SupportDistance(u.X,u.Y,tw.X+1,tw.Y+1)<=2 && u.Elevation>0));
            if(onRoof<1) {
                resourceOutpostManned=false;
                return false;
            }
            totalRanged+=onRoof;
        }
        int minGarrison=standingLookouts.Count*2+standingSquares.Count*4;
        resourceOutpostManned=totalRanged>=minGarrison;
        return resourceOutpostManned;
    }

    private bool ResourceProtected(int x,int y)
    {
        return FrontierMoatGroundReserved(x,y) || previousPerimeters.Any(p=>p.Reserved(x,y)) || shared!=null && shared.Reserved(x,y) ||
            reservedOuter!=null && reservedOuter.Reserved(x,y) ||
            curtain!=null && curtain.Any(s=>SupportDistance(x,y,s.X,s.Y)<=3) ||
            frontierEarlyPost!=null && frontierEarlyPost.Any(s=>SupportDistance(x,y,s.X,s.Y)<=3);
    }

    private HashSet<int> CollectResourceOutpostForbidTiles(List<Building> buildings)
    {
        var forbid=new HashSet<int>();
        int w=GameWorld.NativeWidth;
        if(frontierMoat!=null) {
            foreach(var patch in frontierMoat) {
                if(patch.Completed || patch.Attempts>=4 || patch.MarkAttempts>=4)continue;
                for(int dx=-3;dx<=3;dx++)for(int dy=-3;dy<=3;dy++)
                    if(GameWorld.ContainsCoordinate(patch.X+dx,patch.Y+dy))
                        forbid.Add((patch.X+dx)*w+(patch.Y+dy));
            }
        }
        var lushFarms=ActiveLushFarmReserve(resourceTerrain,buildings);
        if(lushFarms!=null) forbid.UnionWith(lushFarms);
        if(curtain!=null) {
            foreach(var s in curtain)
                for(int dx=-3;dx<=3;dx++)for(int dy=-3;dy<=3;dy++)
                    if(GameWorld.ContainsCoordinate(s.X+dx,s.Y+dy))
                        forbid.Add((s.X+dx)*w+(s.Y+dy));
        }
        if(frontierEarlyPost!=null) {
            foreach(var s in frontierEarlyPost)
                for(int dx=-3;dx<=3;dx++)for(int dy=-3;dy<=3;dy++)
                    if(GameWorld.ContainsCoordinate(s.X+dx,s.Y+dy))
                        forbid.Add((s.X+dx)*w+(s.Y+dy));
        }
        return forbid;
    }

    // A private resource district never changes shared wall ownership or stage.
    // Phase 5 Tier B Fortified Resource Outpost: haul gates + 4-5 +2 Lookouts (110) +
    // 1 Square Tower (113, artillery=true) + verified stairs, or ConstrainedFallback -> Tier A!
    private TeamEnclosure PlanResourceDistrict(List<Building> cluster,List<Building> buildings,
        out TeamEnclosure.OutpostBlueprintInfo outpostInfo,out HashSet<int> roads)
    {
        int effectiveMapSize=mapMax>mapMin ? mapMax-mapMin : 800;
        var extraForbid=CollectResourceOutpostForbidTiles(buildings);
        var rings=MoatAllRings();
        if(reservedOuter!=null && !rings.Contains(reservedOuter)) rings.Add(reservedOuter);
        return TeamEnclosure.PlanResourceOutpost(home,cluster,enemy,buildings,resourceTerrain,
            rings,out outpostInfo,out roads,extraForbid,CastleScratch,effectiveMapSize);
    }

    private void SurveyResourcePerimeter(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings,List<Soldier> foes=null)
    {
        if(tick<nextResourceSurvey)return;
        nextResourceSurvey=tick+1800;
        if(resourcePerimeter!=null || hud==null)return;
        if(!IsRing1SealedForOutpost(buildings,resourceTerrain)) {
            ResourceSurveyResult(tick,"waiting for Ring 1 seal before planning Tier B outpost");
            return;
        }
        var clusters=FindExposedRemoteResourceClusters(own,buildings,resourceTerrain);
        bool ring2Sealed=IsRing2SealedForOutpost(buildings,resourceTerrain);
        int effectiveThreat=Math.Max(threatCount,frontierThreat);
        bool postRing2Relaxed=ring2Sealed && effectiveThreat<TeamEnclosure.OutpostPostRing2MaxThreatCount;
        int attempts=0;
        bool eligible=false, contested=false, sawFallback=false, unaffordable=false;
        TeamEnclosure.OutpostBlueprintInfo fallbackInfo=null;
        foreach(var cluster in clusters) {
            if(cluster.Count<3 && !(cluster.Count>=2 && cluster.Any(b=>b.Type==IronMine || b.Type==Quarry)))continue;
            if(attempts++>=4)break;
            eligible=true;
            int cx=(cluster.Min(b=>b.X)+cluster.Max(b=>b.X))/2;
            int cy=(cluster.Min(b=>b.Y)+cluster.Max(b=>b.Y))/2;
            if(IsRemoteClusterContestedByClearance(tick,cluster,cx,cy,foes,true)) {
                contested=true;
                continue;
            }
            TeamEnclosure.OutpostBlueprintInfo info;
            HashSet<int> roads;
            var plan=PlanResourceDistrict(cluster,buildings,out info,out roads);
            if(plan==null || info==null || info.Status!=OutpostRecipeStatus.FullRecipe) {
                sawFallback=true;
                if(fallbackInfo==null || (info!=null && (info.LookoutCount+info.SquareCount)>(fallbackInfo.LookoutCount+fallbackInfo.SquareCount)))
                    fallbackInfo=info;
                continue;
            }
            resourceOutpostLastBill=info.StoneBill;
            if(!TeamEnclosure.CanAffordTierBOutpost(true,hud->gold,hud->total_food,hud->resources[GoodStone],
                info.StoneBill,true,ring2Sealed,effectiveThreat)) {
                unaffordable=true;
                continue;
            }
            resourcePerimeter=plan;
            resourceCurtain=plan.WorkFor(seat,new[]{seat}).Select(LocalSite).ToList();
            resourceRoads.UnionWith(roads);
            resourceLastProgress=tick;
            resourceOutpostStatus=OutpostRecipeStatus.FullRecipe;
            resourceOutpostFallback=false;
            resourceOutpostManned=false;
            Log(tick,"Resource perimeter Tier B: surveyed fortified outpost for "+cluster.Count+" remote sites ("+info.Reason+").");
            return;
        }
        if(sawFallback && !unaffordable && !contested) {
            resourceOutpostStatus=OutpostRecipeStatus.ConstrainedFallback;
            resourceOutpostFallback=true;
            ResourceSurveyResult(tick,fallbackInfo!=null && !String.IsNullOrEmpty(fallbackInfo.Reason)
                ? fallbackInfo.Reason
                : "ConstrainedFallback: <2 outpost tower sites fit; retaining Tier A patrol");
            return;
        }
        if(contested) {
            ResourceSurveyResult(tick,"remote cluster contested; waiting for Phase 1 Clearance FSM");
            return;
        }
        if(unaffordable) {
            resourceOutpostFallback=false;
            ResourceSurveyResult(tick,postRing2Relaxed
                ? "waiting for Tier B reserves (gold>=150, food>=35, stone>=bill+15); Tier A patrol covers cluster"
                : "waiting for Tier B reserves (gold>=900, food>=40, stone>=bill+25); Tier A patrol covers cluster");
            return;
        }
        resourceOutpostFallback=false;
        resourceOutpostStatus=OutpostRecipeStatus.None;
        ResourceSurveyResult(tick,!eligible ? "no exposed eligible resource cluster" : "no feasible Tier B outpost contour");
    }

    private bool CanRunFrontierResourceOutpost(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings)
    {
        if(hud==null || own==null)return false;
        if(LayerOptionalDefenseFunded(hud,own))return true;
        if(frontierName!=null && (!own.Any(b=>b.Type==StoneBarracks) || !own.Any(b=>b.Type==Armoury)))return false;
        if(resourcePerimeter!=null)
            return hud->gold>=100 && hud->total_food>=25;
        if(tick<nextResourceSurvey)return false;
        if(hud->gold>=TeamEnclosure.OutpostGoldFloor && hud->total_food>=TeamEnclosure.OutpostFoodFloor)return true;
        return Math.Max(threatCount,frontierThreat)<TeamEnclosure.OutpostPostRing2MaxThreatCount &&
            hud->gold>=TeamEnclosure.OutpostPostRing2GoldFloor &&
            hud->total_food>=TeamEnclosure.OutpostPostRing2FoodFloor &&
            IsRing2SealedForOutpost(buildings,resourceTerrain);
    }

    private bool BuildFrontierResourcePerimeter(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings,List<Soldier> foes=null)
    {
        if(frontierName==null || home==null || drawing!=null || IsPeaceEcoBoom(hud))return false;
        if(threatCount>=6 || frontierThreat>=4 || castleDefenseStarted!=0) {resourceHomeStable=0;return false;}
        var activeFoes=foes ?? observedAllEnemyUnits ?? observedEnemyTroops;
        SurveyResourcePerimeter(tick,hud,own,buildings,activeFoes);
        if(resourcePerimeter==null || tick<nextResourceBuild || tick%60!=0 || hud->gold<100 || hud->total_food<25)return false;
        nextResourceBuild=tick+180;
        bool closed=resourcePerimeter.IsClosed(buildings,resourceTerrain);
        if(closed && !resourceClosed)Log(tick,"Resource perimeter: physical Tier B fortified outpost complete; worker haul roads retained.");
        resourceClosed=closed;
        int verified=0;
        // Build order: haul gates (0) -> priority +2 towers (Square 113 then Lookouts 110) (1-2) -> tower-access landing walls (3) -> verified stairs (4) -> curtain walls (5).
        foreach(var site in resourceCurtain
            .OrderBy(s=>IsStoneGateMapper(s.Mapper) ? 0 : s.Mapper==SquareTowerMapper ? 1 : s.Mapper==LookoutTowerMapper ? 2 :
                s.TowerAccess ? 3 : s.Mapper==StairMapper ? 4 : 5)
            .ThenBy(s=>s.X).ThenBy(s=>s.Y)) {
            var tile=resourceTerrain(site.X,site.Y);
            bool wall=site.Mapper==WallMapper;
            bool exists=wall ? TeamEnclosure.NaturalBarrier(tile) || TeamEnclosure.Wall(tile) && tile.wall_owner_layer+1==seat ||
                buildings.Any(b=>b.Id==tile.structure_layer && b.Owner==seat && (TeamEnclosure.Gate(b.Type)||TeamEnclosure.Tower(b.Type))) :
                site.Mapper==StairMapper ? TeamEnclosure.Stair(tile) : own.Any(b=>(CastleTowerMapper(site.Mapper)?b.Type==TowerStructureForMapper(site.Mapper):TeamEnclosure.Gate(b.Type)) &&
                    SupportDistance(b.X,b.Y,site.X,site.Y)<=3);
            site.Confirmed=exists;
            if(exists) {verified++;continue;}
            if(site.Next>tick || site.Tries>=5 || tile.path_connection_layer<=0 || tile.structure_layer!=0 || TeamEnclosure.Wall(tile))continue;
            // All planned haul gates must actually stand before walls/towers narrow worker traffic.
            if(!IsStoneGateMapper(site.Mapper) && resourceCurtain.Any(s=>IsStoneGateMapper(s.Mapper) && !s.Confirmed))continue;
            if(site.Mapper==StairMapper || site.TowerAccess) {
                if(!own.Any(b=>TeamEnclosure.Tower(b.Type) && SupportDistance(b.X,b.Y,site.X,site.Y)<=10))continue;
            }
            // Phase 1 Clearance FSM check before every outpost build order (avoid wasted tries / false bypasses).
            if(IsBuildSiteContestedByClearance(tick,site.X,site.Y,site.Mapper,0,activeFoes))continue;
            int cost=ResourceSiteStoneCost(site.Mapper);
            int margin=(IsStoneGateMapper(site.Mapper) || CastleTowerMapper(site.Mapper)) ? 10 : 5;
            if(hud->resources[GoodStone]<cost+margin)continue;
            LogEstateOrder(tick,hud,"resource perimeter",site.Mapper,site.X,site.Y,"assigned Tier B outpost site");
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
