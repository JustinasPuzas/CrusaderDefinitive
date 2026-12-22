using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crusader.Game;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private sealed class Site
    {
        public int X,Y,EndX,EndY,Mapper,Tries,Next;
        public int LastAttempt=-1,LastProblemReportAttempt=-1,OutletBypassAttempts;
        public bool Confirmed,TowerAccess,KeepPost,DividerSite,LastAttemptInPeace;
    }
    private const int TowerPlacementInFlightWindow=80;
    private const int SharedUnionMinDefenseArmy=25;
    private const int BypassTileCooldownTicks=360;
    private const int MaxBypassCallsPerTick=2;
    private const int Ring3MaxSitesScannedPerTick=48;
    private const int Ring2WartimeMinArmy=35;
    private const int Ring2WartimeMaxThreat=4;
    private const int Ring2WartimeMinStone=30;
    private const int Ring2CrenelWindowTarget=12;
    private const int Ring2CrenelWindowMinStone=25;
    private const int Ring2CrenelWindowMaxThreat=4;
    private const int Ring3WartimeMinArmy=45;
    private const int Ring3WartimeMaxThreat=4;
    private const int Ring3WartimeMinStone=40;

    private static bool SharedUnionWallThrottledForDefense(
        bool isFrontier,bool peaceActive,bool isAlliedUnion,int ringStage,
        bool observedRepair,int ownArmy,int closeThreat,int frontierThreatLevel,int incomingCount)
    {
        if(!isFrontier || peaceActive || !isAlliedUnion || ringStage<2 || observedRepair)
            return false;
        bool activeCloseThreat=closeThreat>0 || frontierThreatLevel>=5 || incomingCount>0;
        return ownArmy<SharedUnionMinDefenseArmy || activeCloseThreat;
    }

    private bool IsSharedUnionCurtainThrottled(int tick,E.PlayStateReturnData* hud,bool observedRepair)
    {
        if(shared==null || !shared.IsAlliedUnion)return false;
        int activeIncoming=(castleIncomingCount>0 && tick>=castleIncomingTick && tick-castleIncomingTick<=300)
            ? castleIncomingCount : 0;
        int ownArmy=CountFrontierCombatTroops(hud);
        return SharedUnionWallThrottledForDefense(frontierName!=null,peaceActive,shared.IsAlliedUnion,
            Math.Max(ringStage,shared.PlanStage),observedRepair,ownArmy,closeWorkforceThreat,
            frontierThreat,activeIncoming);
    }

    private static bool Ring2WallThrottledForArmyReadiness(
        bool isFrontier,bool peaceActive,int ringStage,bool ring2Sealed,bool observedRepair,
        int ownArmy,int activeThreat,int stone,bool checkStone=true)
    {
        if(!isFrontier || peaceActive || ringStage!=2 || ring2Sealed || observedRepair)
            return false;
        if(ownArmy<Ring2WartimeMinArmy || activeThreat>=Ring2WartimeMaxThreat)
            return true;
        return checkStone && stone<Ring2WartimeMinStone;
    }

    private bool IsRing2AdoptionThrottled(E.PlayStateReturnData* hud,bool isAlliedUnion=false)
    {
        if(frontierName==null || peaceActive || isAlliedUnion)return false;
        int ownArmy=CountFrontierCombatTroops(hud);
        int activeThreat=Math.Max(threatCount,frontierThreat);
        int stone=hud!=null ? hud->resources[GoodStone] : 0;
        return Ring2WallThrottledForArmyReadiness(true,false,2,false,false,
            ownArmy,activeThreat,stone,true);
    }

    private bool IsRing2CurtainThrottled(E.PlayStateReturnData* hud,bool observedRepair,bool checkStone=true)
    {
        if(shared==null || shared.IsAlliedUnion)return false;
        int effectiveStage=Math.Max(ringStage,shared.PlanStage);
        if(effectiveStage!=2 || enclosed)return false;
        int ownArmy=CountFrontierCombatTroops(hud);
        int activeThreat=Math.Max(threatCount,frontierThreat);
        int stone=hud!=null ? hud->resources[GoodStone] : 0;
        return Ring2WallThrottledForArmyReadiness(frontierName!=null,peaceActive,effectiveStage,
            enclosed,observedRepair,ownArmy,activeThreat,stone,checkStone);
    }

    private static bool SealedRing2CrenelWindowActive(
        bool isFrontier,bool peaceBoom,bool ring2Sealed,bool hasPlannedBelt,
        int standingRing2Crenels,int stone,int activeThreat,int totalFood)
    {
        if(!isFrontier || peaceBoom || !ring2Sealed || !hasPlannedBelt)
            return false;
        if(standingRing2Crenels>=Ring2CrenelWindowTarget)
            return false;
        return stone>=Ring2CrenelWindowMinStone &&
            activeThreat<Ring2CrenelWindowMaxThreat &&
            totalFood>=10;
    }

    private TeamEnclosure FindSealedRing2ForCrenelWindow(List<Building> buildings,Func<int,int,E.LogicDebugInfo> read,E.PlayStateReturnData* hud=null)
    {
        TeamEnclosure cand=Ring2Layer;
        if(cand==null && shared!=null && shared.PlanStage==2)cand=shared;
        if(cand==null && previousPerimeters!=null) {
            for(int i=previousPerimeters.Count-1;i>=0;i--) {
                var r=previousPerimeters[i];
                if(r!=null && r.PlanStage==2) { cand=r; break; }
            }
        }
        if(cand==null || !cand.HasPlannedWallBelt || cand.BeltInfo==null || cand.BeltInfo.CrenelSites.Count==0)
            return null;
        SyncAlliedOwnersToEnclosure(cand,hud);
        return cand.LayerSealed(buildings,read) ? cand : null;
    }

    private bool TryPlaceSealedRing2PriorityCrenel(int tick,E.PlayStateReturnData* hud,List<Building> own,
        List<Building> buildings,List<Soldier> clearanceFoes,Func<int,int,E.LogicDebugInfo> read)
    {
        if(frontierName==null || hud==null || drawing!=null || buildings==null)return false;
        var prevCastleTerrain=castleTerrain;
        if(castleTerrain==null)castleTerrain=read ?? Terrain;
        try {
            ObservePendingWallCourse(tick);
            var ring2=FindSealedRing2ForCrenelWindow(buildings,read ?? castleTerrain,hud);
            if(ring2==null)return false;
            int standingCrenels=0;
            var crenelSites=ring2.BeltInfo.CrenelSites;
            for(int i=0;i<crenelSites.Count;i++)
                if(FriendlyCrenel(crenelSites[i].X,crenelSites[i].Y))standingCrenels++;
            int activeThreat=Math.Max(threatCount,frontierThreat);
            int stone=hud->resources[GoodStone];
            if(!SealedRing2CrenelWindowActive(true,IsPeaceEcoBoom(hud),true,true,
                standingCrenels,stone,activeThreat,hud->total_food))
                return false;
            int reserve=CastleServicePolicy.StoneReserve(own!=null && own.Any(b=>b.Type==StoneBarracks));
            if(stone<1+reserve)return false;

            int w=GameWorld.NativeWidth;
            int cadence=PeacePhasePolicy.CurtainBuildCadenceTicks(false,true,false,CurrentPeacePhase(hud));
            var orderedCrenels=crenelSites
                .OrderBy(s=>enemy!=null ? SupportDistance(s.X,s.Y,enemy.X,enemy.Y) : 0)
                .ThenBy(s=>s.X).ThenBy(s=>s.Y).ToList();

            Func<int,int,bool> tileCooling=(tx,ty)=>{
                int until;
                return nextWidthTrial!=null && nextWidthTrial.TryGetValue(tx*w+ty,out until) && tick<until;
            };
            Func<int,int,int,bool> siteBlockedByEnemies=(tx,ty,mapper)=>{
                var probe=new Site{X=tx,Y=ty,Mapper=mapper};
                return IsPeaceOutpostBlockedSite(probe,clearanceFoes) ||
                    IsBuildSiteContestedByClearance(tick,tx,ty,mapper,0,clearanceFoes,false);
            };
            Action<int,int,int,int,string> issueDrag=(tx,ty,mapper,depth,reason)=>{
                var placedSite=new Site{X=tx,Y=ty,Mapper=mapper};
                pendingWallDepth=depth;
                pendingWallCourse=placedSite;
                pendingTowerScreen=false;
                drawing=placedSite;
                drawPhase=0;
                MouseX=tx;
                MouseY=ty;
                LogEstateOrder(tick,hud,mapper==CrenelMapper ? "crenellation" : "wall widening",mapper,tx,ty,reason);
                playerOrders.BeginMapTool((Enums.eMappers)mapper);
                if(nextWidthTrial!=null)nextWidthTrial[tx*w+ty]=tick+7200;
                nextCurtainBuild=tick+cadence;
            };

            // Pass 1: Place CRENAL=26 immediately on any enemy-facing Ring 2 crenel site whose backing C3 already stands.
            var eligible=new List<TeamEnclosure.Site>();
            for(int i=0;i<orderedCrenels.Count;i++) {
                var s=orderedCrenels[i];
                if(FriendlyCrenel(s.X,s.Y) || tileCooling(s.X,s.Y))continue;
                if(!CrenelSiteGroundClear(s.X,s.Y,buildings,ring2))continue;
                if(siteBlockedByEnemies(s.X,s.Y,CrenelMapper))continue;
                if(CrenelCourseClear(s.X,s.Y,buildings,ring2)) {
                    issueDrag(s.X,s.Y,CrenelMapper,4,"sealed Ring 2 priority CRENAL=26 window");
                    return true;
                }
                eligible.Add(s);
            }

            // Pass 2: Place backing C3 (d=2) directly behind enemy-facing crenel sites whose backing C2 already stands
            // so the 3-thick wall belt (C1+C2+C3+CRENAL=26) stays solid with zero hollow pockets.
            int[] dxs={-1,1,0,0}, dys={0,0,-1,1};
            for(int i=0;i<eligible.Count;i++) {
                var s=eligible[i];
                for(int d=0;d<4;d++) {
                    int c3x=s.X+dxs[d], c3y=s.Y+dys[d];
                    if(ring2.WallBeltRoleAt(c3x,c3y)!=CastlePlanScratch.RoleCourse3)continue;
                    if(FriendlyCourse(c3x,c3y) || tileCooling(c3x,c3y))continue;
                    bool hasPlannedC2=false, hasBuiltC2=false;
                    for(int d2=0;d2<4;d2++) {
                        int nx=c3x+dxs[d2], ny=c3y+dys[d2];
                        if(ring2.WallBeltRoleAt(nx,ny)==CastlePlanScratch.RoleCourse2) {
                            hasPlannedC2=true;
                            if(FriendlyCourse(nx,ny))hasBuiltC2=true;
                        }
                    }
                    if(hasPlannedC2 ? !hasBuiltC2 : !HasSolidWallNeighbor(c3x,c3y))continue;
                    if(!WallBeltCourseClear(c3x,c3y,buildings,ring2,CastlePlanScratch.RoleCourse3))continue;
                    if(siteBlockedByEnemies(c3x,c3y,WallMapper))continue;
                    issueDrag(c3x,c3y,WallMapper,3,"sealed Ring 2 CRENAL=26 backing C3 (d=2)");
                    return true;
                }
            }

            // Pass 3: Place backing C2 (d=1) directly behind enemy-facing crenel columns (adjacent to sealed C1).
            for(int i=0;i<eligible.Count;i++) {
                var s=eligible[i];
                for(int d=0;d<4;d++) {
                    int c3x=s.X+dxs[d], c3y=s.Y+dys[d];
                    if(ring2.WallBeltRoleAt(c3x,c3y)!=CastlePlanScratch.RoleCourse3)continue;
                    if(!FriendlyCourse(c3x,c3y) && (tileCooling(c3x,c3y) || !WallBeltCourseClear(c3x,c3y,buildings,ring2,CastlePlanScratch.RoleCourse3)))continue;
                    for(int d2=0;d2<4;d2++) {
                        int c2x=c3x+dxs[d2], c2y=c3y+dys[d2];
                        if(ring2.WallBeltRoleAt(c2x,c2y)!=CastlePlanScratch.RoleCourse2)continue;
                        if(FriendlyCourse(c2x,c2y) || tileCooling(c2x,c2y))continue;
                        if(!HasSolidWallNeighbor(c2x,c2y))continue;
                        if(!WallBeltCourseClear(c2x,c2y,buildings,ring2,CastlePlanScratch.RoleCourse2))continue;
                        if(siteBlockedByEnemies(c2x,c2y,WallMapper))continue;
                        issueDrag(c2x,c2y,WallMapper,2,"sealed Ring 2 CRENAL=26 backing C2 (d=1)");
                        return true;
                    }
                }
            }
            return false;
        } finally {
            castleTerrain=prevCastleTerrain;
        }
    }

    private static bool Ring3WallThrottledForArmyReadiness(
        bool isFrontier,bool peaceActive,int ringStage,bool observedRepair,
        int ownArmy,int activeThreat,int stone,bool checkStone=true)
    {
        if(!isFrontier || peaceActive || ringStage<3 || observedRepair)
            return false;
        if(ownArmy<Ring3WartimeMinArmy || activeThreat>=Ring3WartimeMaxThreat)
            return true;
        return checkStone && stone<Ring3WartimeMinStone;
    }

    private bool IsRing3CurtainThrottled(E.PlayStateReturnData* hud,bool observedRepair,bool checkStone=true)
    {
        if(shared==null)return false;
        int effectiveStage=Math.Max(ringStage,shared.PlanStage);
        if(effectiveStage<3)return false;
        int ownArmy=CountFrontierCombatTroops(hud);
        int activeThreat=Math.Max(threatCount,frontierThreat);
        int stone=hud!=null ? hud->resources[GoodStone] : 0;
        return Ring3WallThrottledForArmyReadiness(frontierName!=null,peaceActive,effectiveStage,
            observedRepair,ownArmy,activeThreat,stone,checkStone);
    }
    private List<Site> curtain;
    private List<Site> frontierEarlyPost;
    private int nextEarlyPostSurvey;
    private readonly HashSet<int> alliedLords;
    private TeamEnclosure shared;
    private int nextSharedSurvey=100,nextBypass,nextCurtainBuild;
    private Dictionary<int,int> bypassTileCooldownUntil;
    private bool bypassCallsInitialized;
    private int bypassCallsTick,bypassCallsThisTick,ring3ScanCursor;
    private HashSet<string> layerObservedOpenGates;
    private HashSet<string> failedTowerStairKeys;
    private HashSet<string> FailedTowerStairKeys
    {
        get { return failedTowerStairKeys ?? (failedTowerStairKeys = new HashSet<string>()); }
    }
    private bool enclosed;
    private Site drawing;
    private int drawPhase;
    private int frontX, frontY;
    private string wallPlanPath, wallRevision, wallUnionGroup, wallDividerTag;
    private int wallPlanStage;
    private readonly Dictionary<int,string> wallRequests=new Dictionary<int,string>();
    private static bool WallOrBuilding(E.LogicDebugInfo cell)
    { return cell.structure_layer!=0 || StandingWall(cell); }
    private static bool StandingWall(E.LogicDebugInfo cell)
    { return TeamEnclosure.Wall(cell); }

    private static string SanitizeWallToken(string value)
    {
        if(String.IsNullOrEmpty(value))return "";
        var chars=new char[value.Length];
        int len=0;
        for(int i=0;i<value.Length;i++) {
            char c=value[i];
            if((c>='a' && c<='z') || (c>='A' && c<='Z') || (c>='0' && c<='9') || c=='-' || c=='_')
                chars[len++]=c;
        }
        return new string(chars,0,len);
    }

    private string FrontierWallPath(List<Building> group)
    {
        return FrontierWallPath(group,0,null,null);
    }

    private string FrontierWallPath(List<Building> group,int stage,string unionGroup,string dividerTag)
    {
        if(councilFile==null || group==null || group.Count==0)return null;
        string basePath=councilFile+".walls-"+String.Join("-",group.OrderBy(k=>k.Owner).Select(k=>k.Owner));
        if(stage<=0 && String.IsNullOrEmpty(unionGroup) && String.IsNullOrEmpty(dividerTag))
            return basePath;
        string uTag=SanitizeWallToken(String.IsNullOrEmpty(unionGroup) ? TeamEnclosure.FormatUnionGroup(group) : unionGroup);
        string dTag=SanitizeWallToken(dividerTag);
        return basePath+".s"+stage+"."+(String.IsNullOrEmpty(uTag) ? "solo" : uTag)+(String.IsNullOrEmpty(dTag) ? "" : "."+dTag);
    }

#if HEADLESS_LOCKSTEP
    // Building decisions only run every tenth step. The intervening step is
    // behind the peer frame barrier and has no wall readers. Coalesce each
    // writer's changes there, including follower requests to the architect.
    private readonly Dictionary<string,string> pendingWalls=new Dictionary<string,string>();

    private void FlushFrontierWalls(int tick)
    {
        if(tick%10!=1 || pendingWalls.Count==0) return;
        foreach(var update in pendingWalls) Publish(update.Key,update.Value);
        pendingWalls.Clear();
    }
#endif

    private void SendWallUpdate(string path,string value)
    {
#if HEADLESS_LOCKSTEP
        pendingWalls[path]=value;
#else
        Publish(path,value);
#endif
    }

    private bool ReadFrontierWall(string path,List<Building> group,out int stage,out string revision,out TeamEnclosure plan)
    {
        string unionGroup,dividerTag;
        return ReadFrontierWall(path,group,out stage,out revision,out unionGroup,out dividerTag,out plan);
    }

    private bool ReadFrontierWall(string path,List<Building> group,out int stage,out string revision,
        out string unionGroup,out string dividerTag,out TeamEnclosure plan)
    {
        stage=0; revision=null; unionGroup=""; dividerTag=""; plan=null;
        if(path==null) return false;
        string value=null;
#if HEADLESS_LOCKSTEP
        // The architect can revise its own work more than once in a step.
        pendingWalls.TryGetValue(path,out value);
#endif
        if(value==null && !File.Exists(path)) return false;
        string[] parts=(value ?? File.ReadAllText(path)).Split('\n');
        Guid id;
        if(parts.Length==3) {
            if(!int.TryParse(parts[0],out stage) || stage<0 || stage>3 || !Guid.TryParse(parts[1],out id))
                throw new InvalidDataException("Invalid Frontier enclosure publication.");
            revision=parts[1];
            plan=TeamEnclosure.Import(parts[2],group);
            unionGroup=plan.UnionGroup ?? "";
            dividerTag=plan.DividerTag ?? "";
            return true;
        }
        if(parts.Length==5) {
            if(!int.TryParse(parts[0],out stage) || stage<0 || stage>3 || !Guid.TryParse(parts[1],out id))
                throw new InvalidDataException("Invalid Frontier enclosure publication.");
            revision=parts[1];
            unionGroup=parts[2].Trim();
            dividerTag=parts[3].Trim();
            plan=TeamEnclosure.Import(parts[4],group);
            string expectedGroup=TeamEnclosure.FormatUnionGroup(group);
            if(!String.IsNullOrEmpty(unionGroup) && !String.IsNullOrEmpty(expectedGroup) &&
                !String.Equals(unionGroup,expectedGroup,StringComparison.Ordinal))
                throw new InvalidDataException("Frontier enclosure union group mismatch.");
            if(!String.IsNullOrEmpty(unionGroup) && !String.IsNullOrEmpty(plan.UnionGroup) &&
                !String.Equals(unionGroup,plan.UnionGroup,StringComparison.Ordinal))
                throw new InvalidDataException("Frontier enclosure payload union group mismatch.");
            if(!String.IsNullOrEmpty(dividerTag) && !String.IsNullOrEmpty(plan.DividerTag) &&
                !String.Equals(dividerTag,plan.DividerTag,StringComparison.Ordinal))
                throw new InvalidDataException("Frontier enclosure divider tag mismatch.");
            return true;
        }
        throw new InvalidDataException("Invalid Frontier enclosure publication.");
    }

    private bool ConflictsWithResourceRoad(TeamEnclosure plan)
    {
        if(plan==null || resourcePerimeter==null)return false;
        // Stage 3 encloses the outer basin; BuildCurtain already routes individual wall tiles around
        // FrontierResourceReserved via BypassCurtain, so only reject if a non-wall structure sits on a road.
        if(plan.PlanStage>=3)
            return plan.Sites.Any(site=>FrontierResourceReserved(site.X,site.Y) &&
                site.Mapper!=WallMapper && !IsStoneGateMapper(site.Mapper));
        return plan.Sites.Any(site=>
            FrontierResourceReserved(site.X,site.Y) && !IsStoneGateMapper(site.Mapper));
    }

    private void PublishFrontierWall()
    {
        wallRevision=Guid.NewGuid().ToString("N");
        wallUnionGroup=!String.IsNullOrEmpty(shared.UnionGroup) ? shared.UnionGroup : TeamEnclosure.FormatUnionGroup(shared.Keeps);
        wallDividerTag=!String.IsNullOrEmpty(shared.DividerTag) ? shared.DividerTag : TeamEnclosure.FormatDividerTag(shared.Keeps,wallPlanStage,shared.HasDivider);
        string payload=wallPlanStage+"\n"+wallRevision+"\n"+wallUnionGroup+"\n"+wallDividerTag+"\n"+shared.Export();
        SendWallUpdate(wallPlanPath,payload);
        if(councilFile!=null && wallPlanStage>=1 && wallPlanStage<=3 && shared.Keeps!=null && shared.Keeps.Count>=2) {
            string stagePath=FrontierWallPath(shared.Keeps,wallPlanStage,wallUnionGroup,wallDividerTag);
            if(!String.IsNullOrEmpty(stagePath) && !String.Equals(stagePath,wallPlanPath,StringComparison.Ordinal))
                SendWallUpdate(stagePath,payload);
        }
    }

    private TeamEnclosure PlanSoloRingForStage(Building opponent,List<Building> buildings,TeamEnclosure previous,int stage)
    {
        if(home==null || previous==null)return null;
        var read=layerTerrain ?? Terrain;
        int effectiveMapSize=mapMax>mapMin ? mapMax-mapMin : 800;
        var soloGroup=new List<Building>{home};
        if(stage>=3)
            return TeamEnclosure.PlanRing3(soloGroup,opponent,buildings,read,InnerLayer,previous,CastleScratch,effectiveMapSize);
        if(stage==2)
            return TeamEnclosure.PlanRing2(soloGroup,opponent,buildings,read,previous,CastleScratch,effectiveMapSize);
        return null;
    }

    private TeamEnclosure TryPlanAlliedUnionForStage(List<Building> group,Building opponent,List<Building> buildings,
        TeamEnclosure previous,int stage)
    {
        if(group==null || group.Count<2 || previous==null || stage<2)return null;
        var read=layerTerrain ?? Terrain;
        int effectiveMapSize=mapMax>mapMin ? mapMax-mapMin : 800;
        var r1Hints=InnerLayer!=null ? (IList<TeamEnclosure>)new[]{InnerLayer} : null;
        if(stage>=3)
            return TeamEnclosure.PlanAlliedUnionRing3(group,opponent,buildings,read,r1Hints,previous,CastleScratch,effectiveMapSize);
        return TeamEnclosure.PlanAlliedUnionRing2(group,opponent,buildings,read,r1Hints,CastleScratch,effectiveMapSize);
    }

    private TeamEnclosure PlanRingForStage(List<Building> group,Building opponent,List<Building> buildings,
        TeamEnclosure previous,int stage)
    {
        var read=layerTerrain ?? Terrain;
        int effectiveMapSize=mapMax>mapMin ? mapMax-mapMin : 800;
        if(stage>=2 && previous!=null) {
            if(group!=null && group.Count>=2) {
                var unionPlan=TryPlanAlliedUnionForStage(group,opponent,buildings,previous,stage);
                if(unionPlan!=null && !ConflictsWithResourceRoad(unionPlan))return unionPlan;
                var soloFallback=PlanSoloRingForStage(opponent,buildings,previous,stage);
                if(soloFallback!=null)return soloFallback;
            } else {
                var soloPlan=stage>=3
                    ? TeamEnclosure.PlanRing3(group,opponent,buildings,read,InnerLayer,previous,CastleScratch,effectiveMapSize)
                    : TeamEnclosure.PlanRing2(group,opponent,buildings,read,previous,CastleScratch,effectiveMapSize);
                if(soloPlan!=null)return soloPlan;
            }
            if(stage>=3)return null;
        }
        return TeamEnclosure.Layered(group,opponent,buildings,read,previous,previous==null?1:2);
    }

    private TeamEnclosure FrontierWallPlan(List<Building> group,Building opponent,List<Building> buildings,
        TeamEnclosure previous,int radius,int stage,bool allowUnsealedCloseUnion=false,bool allowFollowerPublish=false)
    {
        string path=FrontierWallPath(group);
        var read=layerTerrain ?? Terrain;
        if(path==null || group.Count==1) {
            if(previous!=null && !previous.IsClosed(buildings,read))return null;
            var candidate=PlanRingForStage(group,opponent,buildings,previous,stage);
            return ConflictsWithResourceRoad(candidate) ? null : candidate;
        }
        try {
            int existingStage; string revision,uGroup,dTag; TeamEnclosure plan;
            bool published=ReadFrontierWall(path,group,out existingStage,out revision,out uGroup,out dTag,out plan);
            if(published && existingStage>=stage) {
                if(existingStage!=stage) return null;
                wallPlanPath=path; wallPlanStage=stage; wallRevision=revision;
                wallUnionGroup=uGroup; wallDividerTag=dTag;
                return plan;
            }
            bool followerCanPublish=allowFollowerPublish && stage==2 && group.Count>=2 &&
                previous!=null && previous.IsClosed(buildings,read);
            if(seat!=group.Min(k=>k.Owner) && !followerCanPublish) {
                // Non-architect cluster members wait for the architect's published union whenever
                // allied fusion is eligible for this stage (unless follower-first publish is triggered),
                // and fall back cleanly to solo Ring 2/3 when fusion is ineligible.
                if(stage<2 || previous==null || !previous.IsClosed(buildings,read)) return null;
                var unionProbe=TryPlanAlliedUnionForStage(group,opponent,buildings,previous,stage);
                if(unionProbe!=null && !ConflictsWithResourceRoad(unionProbe)) return null;
                var soloFallback=PlanSoloRingForStage(opponent,buildings,previous,stage);
                return soloFallback==null || ConflictsWithResourceRoad(soloFallback) ? null : soloFallback;
            }
            bool bypassClosedCheck=allowUnsealedCloseUnion && stage==2 && group.Count>=2;
            if(published && existingStage+1!=stage || previous!=null && !bypassClosedCheck && !previous.IsClosed(buildings,read)) return null;
            plan=bypassClosedCheck && previous!=null && !previous.IsClosed(buildings,read)
                ? TryPlanAlliedUnionForStage(group,opponent,buildings,previous,stage)
                : PlanRingForStage(group,opponent,buildings,previous,stage);
            if(plan==null || ConflictsWithResourceRoad(plan)) return null;
            if(plan.Keeps.Count<2)return plan;
            string nextRevision=Guid.NewGuid().ToString("N");
            string nextUnionGroup=!String.IsNullOrEmpty(plan.UnionGroup) ? plan.UnionGroup : TeamEnclosure.FormatUnionGroup(group);
            string nextDividerTag=!String.IsNullOrEmpty(plan.DividerTag) ? plan.DividerTag : TeamEnclosure.FormatDividerTag(group,stage,plan.HasDivider);
            string payload=stage+"\n"+nextRevision+"\n"+nextUnionGroup+"\n"+nextDividerTag+"\n"+plan.Export();
            SendWallUpdate(path,payload);
            if(stage>=1 && stage<=3) {
                string stagePath=FrontierWallPath(group,stage,nextUnionGroup,nextDividerTag);
                if(!String.IsNullOrEmpty(stagePath) && !String.Equals(stagePath,path,StringComparison.Ordinal))
                    SendWallUpdate(stagePath,payload);
            }
            wallPlanPath=path; wallPlanStage=stage; wallRevision=nextRevision;
            wallUnionGroup=nextUnionGroup; wallDividerTag=nextDividerTag;
            return plan;
        } catch(IOException) {return null;}
        catch(FormatException) {return null;}
    }

    private void SyncFrontierWalls(int tick,List<Building> buildings)
    {
        if(frontierName==null || councilFile==null || tick%60!=0 || drawing!=null) return;
        var keeps=buildings.Where(k=>IsKeep(k.Type) && frontierBuilders.Contains(k.Owner));
        int effectiveSharedDist=sharedDistance>0 ? sharedDistance : TeamEnclosure.AlliedUnionMaxKeepDistance;
        var group=TeamEnclosure.Cluster(home,keeps,effectiveSharedDist);
        if(group.Count<2) return;
        string path=FrontierWallPath(group);
        try {
            int stage; string revision,uGroup,dTag; TeamEnclosure plan;
            if(!ReadFrontierWall(path,group,out stage,out revision,out uGroup,out dTag,out plan) || stage<ringStage) return;
            if(wallPlanPath!=path || wallRevision!=revision) {
                bool next=shared==null || stage>ringStage || wallPlanPath!=path;
                if(next && shared!=null) previousPerimeters.Add(shared);
                shared=plan; wallPlanPath=path; wallPlanStage=stage; wallRevision=revision;
                wallUnionGroup=uGroup; wallDividerTag=dTag;
                ringStage=stage;
                if(next || curtain==null) curtain=CurtainWork().Select(LocalSite).ToList();
                else RefreshCurtain();
                enclosed=false;
                Log(tick,"Adopted team enclosure "+stage+" for seats "+String.Join(",",group.Select(k=>k.Owner))+
                    (String.IsNullOrEmpty(uGroup) ? "" : " ["+uGroup+(String.IsNullOrEmpty(dTag) ? "" : "/"+dTag)+"]")+".");
            }
            if(seat!=group.Min(k=>k.Owner)) return;
            foreach(int member in group.Select(k=>k.Owner).Where(owner=>owner!=seat)) {
                string requestPath=path+".request-"+member;
                if(!File.Exists(requestPath)) continue;
                string request=File.ReadAllText(requestPath),seen;
                if(wallRequests.TryGetValue(member,out seen) && seen==request) continue;
                wallRequests[member]=request;
                string[] parts=request.Split('|'); int x,y;
                if(parts.Length!=4 || parts[0]!=wallRevision || !int.TryParse(parts[1],out x) || !int.TryParse(parts[2],out y)) continue;
                SyncAlliedOwnersToEnclosure(shared);
                if(shared.TryBypass(x,y,buildings,layerTerrain ?? Terrain,previousPerimeters,CollectFailedCurtainWallKeys())) {
                    PublishFrontierWall(); RefreshCurtain();
                    Log(tick,"Updated team wall around obstruction reported by seat "+member+".");
                }
            }
        } catch(IOException) { }
        catch(FormatException) { }
    }

    private HashSet<int> CollectFailedCurtainWallKeys()
    {
        if(curtain==null || curtain.Count==0)return null;
        HashSet<int> failed=null;
        int w=GameWorld.NativeWidth;
        for(int i=0;i<curtain.Count;i++) {
            var s=curtain[i];
            if(s.Mapper==WallMapper && !s.TowerAccess && !s.Confirmed && s.Tries>=4) {
                if(failed==null)failed=new HashSet<int>();
                failed.Add(s.X*w+s.Y);
            }
        }
        return failed;
    }

    private int BypassTileCooldownExpiry(int x,int y)
    {
        if(bypassTileCooldownUntil==null)return 0;
        int until;
        return bypassTileCooldownUntil.TryGetValue(x*GameWorld.NativeWidth+y,out until) ? until : 0;
    }

    private bool IsBypassTileCooling(int tick,int x,int y)
    {
        if(tick<0 || bypassTileCooldownUntil==null)return false;
        int until;
        return bypassTileCooldownUntil.TryGetValue(x*GameWorld.NativeWidth+y,out until) && tick<until;
    }

    private bool CanInvokeBypassThisTick(int tick)
    {
        if(tick<0)return true;
        if(!bypassCallsInitialized || bypassCallsTick!=tick)return true;
        return bypassCallsThisTick<MaxBypassCallsPerTick;
    }

    private void RecordBypassOutcome(int tick,int x,int y,bool succeeded)
    {
        if(tick<0)return;
        int key=x*GameWorld.NativeWidth+y;
        if(succeeded) {
            if(bypassTileCooldownUntil!=null)bypassTileCooldownUntil.Remove(key);
            return;
        }
        if(bypassTileCooldownUntil==null)bypassTileCooldownUntil=new Dictionary<int,int>();
        if(bypassTileCooldownUntil.Count>512) {
            var expired=new List<int>();
            foreach(var kv in bypassTileCooldownUntil)
                if(kv.Value<=tick)expired.Add(kv.Key);
            for(int i=0;i<expired.Count;i++)bypassTileCooldownUntil.Remove(expired[i]);
        }
        bypassTileCooldownUntil[key]=tick+BypassTileCooldownTicks;
    }

    private bool BypassCurtain(int x,int y,List<Building> buildings)
    {
        return BypassCurtain(-1,x,y,buildings);
    }

    private bool BypassCurtain(int tick,int x,int y,List<Building> buildings)
    {
        if(shared==null)return false;
        if(tick>=0) {
            if(IsBypassTileCooling(tick,x,y))return false;
            if(!bypassCallsInitialized || bypassCallsTick!=tick) {
                bypassCallsInitialized=true;
                bypassCallsTick=tick;
                bypassCallsThisTick=0;
            }
            if(bypassCallsThisTick>=MaxBypassCallsPerTick)return false;
            bypassCallsThisTick++;
        }
        SyncAlliedOwnersToEnclosure(shared);
        var read=layerTerrain ?? Terrain;
        var failed=CollectFailedCurtainWallKeys();
        if(frontierName==null || wallPlanPath==null || shared.Keeps.Count<2) {
            bool soloOk=shared.TryBypass(x,y,buildings,read,previousPerimeters,failed);
            RecordBypassOutcome(tick,x,y,soloOk);
            return soloOk;
        }
        try {
            if(seat!=shared.Keeps.Min(k=>k.Owner)) {
                SendWallUpdate(wallPlanPath+".request-"+seat,wallRevision+"|"+x+"|"+y+"|"+Guid.NewGuid().ToString("N"));
                RecordBypassOutcome(tick,x,y,false);
                return false;
            }
            if(!shared.TryBypass(x,y,buildings,read,previousPerimeters,failed)) {
                RecordBypassOutcome(tick,x,y,false);
                return false;
            }
            PublishFrontierWall();
            RecordBypassOutcome(tick,x,y,true);
            return true;
        } catch(IOException) {
            RecordBypassOutcome(tick,x,y,false);
            return false;
        }
    }

    private bool TrySharedCurtain(int tick,List<Building> buildings,E.PlayStateReturnData* hud)
    {
        var keeps=AlliedKeeps(buildings,hud);
        if(frontierName!=null) {
            var group=TeamEnclosure.Cluster(home,keeps.Where(k=>frontierBuilders.Contains(k.Owner)),sharedDistance);
            if(group.Count<2) return false;
            var opponent=buildings.Where(b=>IsKeep(b.Type) && Opposes(b.Owner))
                .OrderBy(b=>group.Min(k=>Math.Max(Math.Abs(k.X-b.X),Math.Abs(k.Y-b.Y)))).ThenBy(b=>b.Owner).FirstOrDefault();
            shared=FrontierWallPlan(group,opponent,buildings,null,12,0);
        } else shared=TeamEnclosure.Plan(home,keeps,enemy,buildings,Terrain);
        if(shared==null) return false;
        curtain=CurtainWork().Select(LocalSite).ToList();
        Log(tick,"Team enclosure for seats "+String.Join(", ",shared.Keeps.Select(k=>k.Owner))+
            " with "+shared.NaturalTiles+" terrain tiles, "+shared.ExistingWallTiles+
            " allied fortification tiles and "+curtain.Count(s=>CastleTowerMapper(s.Mapper))+" tower sites.");
        return true;
    }
    private static Site LocalSite(TeamEnclosure.Site p)
    {return new Site{X=p.X,Y=p.Y,EndX=p.EndX,EndY=p.EndY,Mapper=p.Mapper,TowerAccess=p.TowerAccess,KeepPost=p.KeepPost,DividerSite=p.DividerSite};}

    private static Site MergeDuplicateCurtainSite(Site current, Site incoming)
    {
        if(current==null)return incoming;
        if(incoming==null)return current;
        bool incomingBetter=
            (incoming.Confirmed!=current.Confirmed) ? incoming.Confirmed :
            (incoming.Tries!=current.Tries) ? incoming.Tries>current.Tries :
            (incoming.TowerAccess!=current.TowerAccess) ? incoming.TowerAccess :
            (incoming.LastAttempt!=current.LastAttempt) ? incoming.LastAttempt>current.LastAttempt :
            (incoming.Next!=current.Next) ? incoming.Next>current.Next :
            (incoming.EndX!=current.EndX) ? incoming.EndX<current.EndX :
            incoming.EndY<current.EndY;
        Site winner=incomingBetter ? incoming : current;
        Site other=incomingBetter ? current : incoming;
        winner.Confirmed=winner.Confirmed || other.Confirmed;
        if(other.Tries>winner.Tries)winner.Tries=other.Tries;
        if(other.LastAttempt>winner.LastAttempt) {
            winner.LastAttempt=other.LastAttempt;
            winner.LastAttemptInPeace=other.LastAttemptInPeace;
        }
        if(other.LastProblemReportAttempt>winner.LastProblemReportAttempt)
            winner.LastProblemReportAttempt=other.LastProblemReportAttempt;
        if(other.OutletBypassAttempts>winner.OutletBypassAttempts)
            winner.OutletBypassAttempts=other.OutletBypassAttempts;
        if(other.Next>winner.Next)winner.Next=other.Next;
        winner.TowerAccess=winner.TowerAccess || other.TowerAccess;
        winner.KeepPost=winner.KeepPost || other.KeepPost;
        winner.DividerSite=winner.DividerSite && other.DividerSite;
        if(winner.EndX==0 && winner.EndY==0 && (other.EndX!=0 || other.EndY!=0)) {
            winner.EndX=other.EndX;
            winner.EndY=other.EndY;
        }
        return winner;
    }

    private IEnumerable<TeamEnclosure.Site> CurtainWork()
    {
        var work=shared.WorkFor(seat,frontierBuilders ?? new[]{seat});
        var dedup=new List<TeamEnclosure.Site>();
        var indexByKey=new Dictionary<Tuple<int,int,int>,int>();
        foreach(var s in work) {
            if(s==null)continue;
            var key=Tuple.Create(s.X,s.Y,s.Mapper);
            int idx;
            if(indexByKey.TryGetValue(key,out idx)) {
                var prev=dedup[idx];
                bool preferIncoming=(prev.Mapper==WallMapper && prev.TowerAccess && !s.TowerAccess) ||
                    (prev.DividerSite && !s.DividerSite && prev.TowerAccess==s.TowerAccess);
                if(preferIncoming) dedup[idx]=s;
            } else {
                indexByKey[key]=dedup.Count;
                dedup.Add(s);
            }
        }
        // Build our side first. Let native allies work through their own AIVs
        // before we check their side for gaps. Gates and tower access keep priority.
        return dedup.OrderBy(s=>s.Mapper==WallMapper && !s.TowerAccess && shared.Keeps.Any(k=>
            k.Owner!=seat && Math.Max(Math.Abs(s.X-k.X),Math.Abs(s.Y-k.Y)) <
                Math.Max(Math.Abs(s.X-home.X),Math.Abs(s.Y-home.Y))));
    }

    private void RefreshCurtain()
    {
        if(shared==null) { enclosed=false; return; }
        var existing=new Dictionary<Tuple<int,int,int>,Site>();
        if(curtain!=null) {
            for(int i=0;i<curtain.Count;i++) {
                var s=curtain[i];
                if(s==null)continue;
                var key=Tuple.Create(s.X,s.Y,s.Mapper);
                Site prev;
                existing[key]=existing.TryGetValue(key,out prev) ? MergeDuplicateCurtainSite(prev,s) : s;
            }
        }
        var rebuilt=new List<Site>();
        var seen=new Dictionary<Tuple<int,int,int>,int>();
        foreach(var p in CurtainWork()) {
            var key=Tuple.Create(p.X,p.Y,p.Mapper);
            int idx;
            if(seen.TryGetValue(key,out idx)) {
                var prev=rebuilt[idx];
                if(p.Mapper==WallMapper && !p.TowerAccess) prev.TowerAccess=false;
                if(!p.DividerSite) prev.DividerSite=false;
                if(p.KeepPost) prev.KeepPost=true;
                if(prev.EndX==0 && prev.EndY==0 && (p.EndX!=0 || p.EndY!=0)) {
                    prev.EndX=p.EndX;
                    prev.EndY=p.EndY;
                }
                continue;
            }
            Site s;
            if(existing.TryGetValue(key,out s)) {
                s.EndX=p.EndX; s.EndY=p.EndY;
                s.TowerAccess=p.TowerAccess;
                s.KeepPost=p.KeepPost;
                s.DividerSite=p.DividerSite;
            } else {
                s=LocalSite(p);
            }
            seen[key]=rebuilt.Count;
            rebuilt.Add(s);
        }
        curtain=rebuilt;
        enclosed=false;
    }

    private void DrawWall()
    {
        // Wall, CRENAL=26, and stair dragging all use the exact 4-phase StepMapTool drag (mouse 0..3).
        int mouse=drawPhase==0 ? 0 : drawPhase==1 ? 1 : drawPhase==2 ? 2 : 3;
        playerOrders.StepMapTool((Enums.eMappers)drawing.Mapper,MouseX,MouseY,mouse,true);
        if((drawing.Mapper==StairMapper || drawing.Mapper==CrenelMapper && (drawing.EndX!=0 || drawing.EndY!=0)) && drawPhase==1) {
            MouseX=drawing.EndX;MouseY=drawing.EndY;
        }
        if (++drawPhase==4) { drawing=null; MouseX=MouseY=-1; }
    }

    private List<Site> Layout(int forward,int across,int width)
    {
        var sites=new List<Site>();
        Action<int,int,int> add=(d,w,m)=>sites.Add(new Site {
            X=home.X+frontX*d-frontY*(w+across), Y=home.Y+frontY*d+frontX*(w+across), Mapper=m
        });
        add(forward,0,frontX!=0?GateEastWestMapper:GateNorthSouthMapper);
        // A Frontier lookout straddles the curtain at its rear edge. Its front
        // projects far enough for shooters to enfilade troops beside the wall.
        int towerForward=forward+(frontierName==null?0:1);
        add(towerForward,-width,LookoutTowerMapper); add(towerForward,width,LookoutTowerMapper);
        if(frontierName!=null)foreach(int side in new[]{-1,1}) {
            int towerX=home.X+frontX*towerForward-frontY*(side*width+across);
            int towerY=home.Y+frontY*towerForward+frontX*(side*width+across);
            sites.Add(new Site{X=towerX-2*frontX,Y=towerY-2*frontY,Mapper=WallMapper,TowerAccess=true});
            sites.Add(new Site{X=towerX-3*frontX,Y=towerY-3*frontY,Mapper=StairMapper,
                EndX=towerX-8*frontX,EndY=towerY-8*frontY});
        }
        for(int side=-1;side<=1;side+=2) {
            for(int w=4;w<=width-2;w++) add(forward,w*side,WallMapper);
            for(int d=forward-2;d>=forward-9;d--) add(d,width*side,WallMapper);
        }
        return sites;
    }
    private void ChooseLayout(int tick)
    {
        int dx=enemy.X-home.X, dy=enemy.Y-home.Y;
        frontX=Math.Abs(dx)>=Math.Abs(dy)?Math.Sign(dx):0;
        frontY=frontX==0?Math.Sign(dy):0;
        int best=int.MinValue;
        foreach(int depth in new[]{16,20,24}) foreach(int offset in new[]{0,-5,5}) foreach(int width in new[]{9,12}) {
            var sites=Layout(depth,offset,width);
            int score=0;
            foreach(var s in sites) {
                var z=Terrain(s.X,s.Y);
                int value=z.path_connection_layer>0 && !WallOrBuilding(z) ? 6 : -24;
                value-=Math.Min(4,z.town_oasis);
                value+=Math.Min(3,z.height_layer/8);
                score+=value*(s.Mapper==WallMapper?1:5);
            }
            score=100*score/(sites.Count+12)-Math.Abs(offset);
            if(score>best) {best=score;curtain=sites;}
        }
        nextStoneReview=0;
        Log(tick,"Castle front planned around gate at "+curtain[0].X+","+curtain[0].Y+" with two flanking towers.");
    }
    private static bool StairSiteCoversTile(Site site,int x,int y,int pad=1)
    {
        if(site==null || site.Mapper!=StairMapper)return false;
        int sdx=Math.Sign(site.EndX-site.X),sdy=Math.Sign(site.EndY-site.Y);
        int endX=site.EndX+sdx,endY=site.EndY+sdy;
        int minX=Math.Min(site.X,endX)-pad,maxX=Math.Max(site.X,endX)+pad;
        int minY=Math.Min(site.Y,endY)-pad,maxY=Math.Max(site.Y,endY)+pad;
        return x>=minX && x<=maxX && y>=minY && y<=maxY;
    }
    private bool IsPlannedTowerStairPad(int x,int y,int pad=1)
    {
        if(!GameWorld.ContainsCoordinate(x,y))return false;
        if(shared!=null && shared.IsStairPadTile(x,y,pad))return true;
        if(previousPerimeters!=null) {
            for(int i=0;i<previousPerimeters.Count;i++)
                if(previousPerimeters[i]!=null && previousPerimeters[i].IsStairPadTile(x,y,pad))return true;
        }
        if(reservedOuter!=null && reservedOuter.IsStairPadTile(x,y,pad))return true;
        if(curtain!=null) {
            for(int i=0;i<curtain.Count;i++)
                if(StairSiteCoversTile(curtain[i],x,y,pad))return true;
        }
        if(frontierEarlyPost!=null) {
            for(int i=0;i<frontierEarlyPost.Count;i++)
                if(StairSiteCoversTile(frontierEarlyPost[i],x,y,pad))return true;
        }
        return false;
    }
    private static void BuildingFootprintBounds(int type,out int minOff,out int maxOff)
    {
        if(type==Orchard || type==DairyFarm) { minOff=-5; maxOff=4; return; }
        if(type==WheatFarm || type==HopsFarm) { minOff=-4; maxOff=4; return; }
        if(type==Cathedral) { minOff=-6; maxOff=6; return; }
        if(type==Church) { minOff=-4; maxOff=4; return; }
        if(type==StoneBarracks) { minOff=CastleServicePolicy.StoneBarracksMinOffset; maxOff=CastleServicePolicy.StoneBarracksMaxOffset; return; }
        if(type==MercenaryPost) { minOff=CastleServicePolicy.MercenaryPostMinOffset; maxOff=CastleServicePolicy.MercenaryPostMaxOffset; return; }
        if(type==BedouinStockade) { minOff=CastleServicePolicy.BedouinStockadeMinOffset; maxOff=CastleServicePolicy.BedouinStockadeMaxOffset; return; }
        if(type==Armoury || type==EngineersGuild || type==Quarry ||
            type==Chapel || type==(int)Enums.eStructs.STRUCT_HEALER) {
            minOff=-3; maxOff=2; return;
        }
        if(type==Granary || type==Market || type==Stockpile || type==Inn || type==Mill ||
            type==Bakery || type==Brewer || type==Fletcher || type==Blacksmith ||
            type==Poleturner || type==Armourer || type==Tanner || type==Dungeon) {
            minOff=-2; maxOff=2; return;
        }
        if(type==Hovel || type==IronMine || type==Hunter) { minOff=-2; maxOff=1; return; }
        minOff=-1; maxOff=1;
    }
    private static bool StairSiteIntersectsBox(Site site,int bx0,int bx1,int by0,int by1,int pad=1)
    {
        if(site==null || site.Mapper!=StairMapper)return false;
        int sdx=Math.Sign(site.EndX-site.X),sdy=Math.Sign(site.EndY-site.Y);
        int endX=site.EndX+sdx,endY=site.EndY+sdy;
        int minX=Math.Min(site.X,endX)-pad,maxX=Math.Max(site.X,endX)+pad;
        int minY=Math.Min(site.Y,endY)-pad,maxY=Math.Max(site.Y,endY)+pad;
        return bx0<=maxX && bx1>=minX && by0<=maxY && by1>=minY;
    }
    private static bool RingStairPadIntersectsBox(TeamEnclosure ring,int bx0,int bx1,int by0,int by1,int pad=1)
    {
        if(ring==null)return false;
        bool hasAisles=(ring.Ring1Info!=null && ring.Ring1Info.StairAisleTiles.Count>0) ||
            (ring.Ring2Info!=null && ring.Ring2Info.StairAisleTiles.Count>0) ||
            (ring.Ring3Info!=null && ring.Ring3Info.StairAisleTiles.Count>0);
        if(hasAisles) {
            int mapW=GameWorld.NativeWidth;
            for(int px=bx0;px<=bx1;px++) {
                if(px<0 || px>=mapW)continue;
                int row=px*mapW;
                for(int py=by0;py<=by1;py++) {
                    if(py<0 || py>=mapW)continue;
                    int key=row+py;
                    if(ring.Ring1Info!=null && ring.Ring1Info.StairAisleTiles.Contains(key))return true;
                    if(ring.Ring2Info!=null && ring.Ring2Info.StairAisleTiles.Contains(key))return true;
                    if(ring.Ring3Info!=null && ring.Ring3Info.StairAisleTiles.Contains(key))return true;
                }
            }
        }
        var sites=ring.Sites;
        if(sites!=null) {
            for(int i=0;i<sites.Count;i++) {
                var s=sites[i];
                if(s==null || s.Mapper!=StairMapper)continue;
                int sdx=Math.Sign(s.EndX-s.X),sdy=Math.Sign(s.EndY-s.Y);
                int endX=s.EndX+sdx,endY=s.EndY+sdy;
                int minX=Math.Min(s.X,endX)-pad,maxX=Math.Max(s.X,endX)+pad;
                int minY=Math.Min(s.Y,endY)-pad,maxY=Math.Max(s.Y,endY)+pad;
                if(bx0<=maxX && bx1>=minX && by0<=maxY && by1>=minY)return true;
            }
        }
        return false;
    }
    private bool FootprintHitsPlannedStairPad(int type,int x,int y)
    {
        int minOff,maxOff;
        BuildingFootprintBounds(type,out minOff,out maxOff);
        int bx0=x+minOff,bx1=x+maxOff,by0=y+minOff,by1=y+maxOff;
        if(RingStairPadIntersectsBox(shared,bx0,bx1,by0,by1,1))return true;
        if(previousPerimeters!=null) {
            for(int i=0;i<previousPerimeters.Count;i++)
                if(RingStairPadIntersectsBox(previousPerimeters[i],bx0,bx1,by0,by1,1))return true;
        }
        if(RingStairPadIntersectsBox(reservedOuter,bx0,bx1,by0,by1,1))return true;
        if(curtain!=null) {
            for(int i=0;i<curtain.Count;i++)
                if(StairSiteIntersectsBox(curtain[i],bx0,bx1,by0,by1,1))return true;
        }
        if(frontierEarlyPost!=null) {
            for(int i=0;i<frontierEarlyPost.Count;i++)
                if(StairSiteIntersectsBox(frontierEarlyPost[i],bx0,bx1,by0,by1,1))return true;
        }
        return false;
    }
    private bool Reserved(int x,int y)
    {
        return FrontierResourceReserved(x,y) || FrontierMoatGroundReserved(x,y) ||
            IsPlannedTowerStairPad(x,y,1) ||
            (previousPerimeters!=null && previousPerimeters.Any(p=>p.Reserved(x,y)) || shared!=null && shared.Reserved(x,y)) ||
            frontierEarlyPost!=null && frontierEarlyPost.Any(s=>Math.Abs(s.X-x)<=3 && Math.Abs(s.Y-y)<=3) ||
            curtain!=null && curtain.Any(s=>Math.Abs(s.X-x)<=3 && Math.Abs(s.Y-y)<=3);
    }

    private void EnsureEarlyFiringPost(int tick,List<Building> own)
    {
        if(frontierName==null || shared!=null || tick<nextEarlyPostSurvey)return;
        nextEarlyPostSurvey=tick+900;
        if(frontierEarlyPost!=null) {
            var tower=frontierEarlyPost.First();
            if(own.Any(b=>b.Type==SquareTower && Math.Abs(b.X-tower.X)<=3 && Math.Abs(b.Y-tower.Y)<=3))return;
            if(tower.Tries<6 && Terrain(tower.X,tower.Y).structure_layer==0)return;
            frontierEarlyPost=null;
        }
        // A six-tile tower has the footprint origin at cursor minus three. Its
        // separate inward ramp leaves the shared perimeter geometry intact.
        int facingX=frontX,facingY=frontY;
        if(facingX==0 && facingY==0) {
            int dx=enemy.X-home.X,dy=enemy.Y-home.Y;
            facingX=Math.Abs(dx)>=Math.Abs(dy)?Math.Sign(dx):0;
            facingY=facingX==0?Math.Sign(dy):0;
            if(facingX==0 && facingY==0)return;
        }
        foreach(int radius in new[]{14,20,26,32})foreach(int side in new[]{-1,1}) {
            int tx=home.X+facingX*radius-facingY*side*12,ty=home.Y+facingY*radius+facingX*side*12;
            bool clear=true;
            for(int dx=-3;dx<=2 && clear;dx++)for(int dy=-3;dy<=2 && clear;dy++) {
                var tile=Terrain(tx+dx,ty+dy);
                clear=GameWorld.ContainsCoordinate(tx+dx,ty+dy) && tile.path_connection_layer>0 &&
                    tile.structure_layer==0 && !StandingWall(tile) &&
                    (shared==null || !shared.Reserved(tx+dx,ty+dy)) && !curtain.Any(s=>Math.Abs(s.X-tx-dx)<=3 && Math.Abs(s.Y-ty-dy)<=3);
            }
            if(!clear)continue;
            foreach(var direction in new[]{new[]{-facingX,-facingY},new[]{-facingY,facingX},new[]{facingY,-facingX}}) {
                int dx=direction[0],dy=direction[1],edge=dx<0 || dy<0 ? 4 : 3;
                bool landing=true;
                for(int step=edge;step<=edge+7 && landing;step++) {
                    int px=tx+dx*step,py=ty+dy*step;
                    var tile=Terrain(px,py);
                    landing=GameWorld.ContainsCoordinate(px,py) && tile.path_connection_layer>0 && tile.structure_layer==0 &&
                        !StandingWall(tile) && !Reserved(px,py);
                }
                if(!landing)continue;
                frontierEarlyPost=new List<Site>{new Site{X=tx,Y=ty,Mapper=SquareTowerMapper},
                    new Site{X=tx+dx*edge,Y=ty+dy*edge,Mapper=WallMapper,TowerAccess=true},
                    new Site{X=tx+dx*(edge+1),Y=ty+dy*(edge+1),Mapper=StairMapper,EndX=tx+dx*(edge+6),EndY=ty+dy*(edge+6)}};
                Log(tick,"Castle firing post planned with a large tower, short wall and inward stairs.");
                return;
            }
        }
    }
    private bool IsBasicLookoutDefenseSite(Site site,List<Building> own)
    {
        if(site==null)return false;
        if(site.Mapper==LookoutTowerMapper)return true;
        if(site.Mapper!=StairMapper && !site.TowerAccess)return false;
        var work=frontierEarlyPost==null ? (IEnumerable<Site>)curtain :
            curtain==null ? frontierEarlyPost : frontierEarlyPost.Concat(curtain);
        if(work!=null) {
            var planned=work.Where(s=>CastleTowerMapper(s.Mapper) && SupportDistance(s.X,s.Y,site.X,site.Y)<=8)
                .OrderBy(s=>SupportDistance(s.X,s.Y,site.X,site.Y)).FirstOrDefault();
            if(planned!=null)return planned.Mapper==LookoutTowerMapper;
        }
        var standing=own==null ? null : own.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) &&
            SupportDistance(b.X,b.Y,site.X,site.Y)<=8)
            .OrderBy(b=>SupportDistance(b.X,b.Y,site.X,site.Y)).FirstOrDefault();
        return standing!=null && standing.Type==LookoutTower;
    }

    private bool HasCompletedClimbableTower(List<Building> own)
    {
        if(own==null || curtain==null)return false;
        var read=castleTerrain ?? layerTerrain ?? Terrain;
        var access=frontierEarlyPost==null ? (IEnumerable<Site>)curtain : frontierEarlyPost.Concat(curtain);
        if(firstCurtain!=null)access=access.Concat(firstCurtain);
        if(resourceCurtain!=null)access=access.Concat(resourceCurtain);
        return own.Any(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) &&
            access.Any(s=>s.Mapper==StairMapper && Math.Abs(s.X-b.X)<=12 && Math.Abs(s.Y-b.Y)<=12 &&
                (s.Confirmed || TeamEnclosure.Stair(read(s.X,s.Y)))));
    }

    private HashSet<int> CurtainStairCells()
    {
        var cells=new HashSet<int>();
        if(curtain==null)return cells;
        foreach(var st in curtain.Where(s=>s.Mapper==StairMapper)) {
            int sx=Math.Sign(st.EndX-st.X),sy=Math.Sign(st.EndY-st.Y);
            int len=Math.Max(Math.Abs(st.EndX-st.X),Math.Abs(st.EndY-st.Y));
            for(int i=0;i<=len;i++)cells.Add((st.X+i*sx)*GameWorld.NativeWidth+(st.Y+i*sy));
        }
        return cells;
    }

    private bool CurtainWallStarted(Func<int,int,E.LogicDebugInfo> read=null,HashSet<int> stairCells=null)
    {
        if(curtain==null)return false;
        var stairs=stairCells ?? CurtainStairCells();
        return curtain.Any(s=>s.Mapper==WallMapper && !s.TowerAccess &&
            !stairs.Contains(s.X*GameWorld.NativeWidth+s.Y) &&
            (s.Confirmed || read!=null && StandingWall(read(s.X,s.Y))));
    }

    private static bool CurtainWallStartDeferred(bool isFrontier,bool peaceful,int remainingPeace,
        bool observedRepair,bool curtainWallStarted,int availableStone,int unbuiltGates,
        int unbuiltWalls,int stockpileQuadCount)
    {
        if(!isFrontier || observedRepair || curtainWallStarted)return false;
        // Owner Opening Rule (Initial Stone -> Priority Towers First, Never Incomplete Wall Stubs):
        // On 0-peace starts AND at P1 fortify start (and peacetime generally), wait until enough stone
        // is available to seal cleanly instead of laying an unsealed wall fragment that raiders walk around.
        int remainingSealCost=Math.Max(0,unbuiltGates)*10+Math.Max(0,(unbuiltWalls+1)/2);
        if(remainingSealCost==0)return false;
        int stockpiles=Math.Max(1,(stockpileQuadCount+3)/4);
        int sealThreshold=Math.Min(remainingSealCost,stockpiles>=2 ? 60 : 36);
        return availableStone<sealThreshold;
    }

    private IEnumerable<Site> FrontierCurtainWork(List<Building> own,int remainingPeace=0,
        bool fullDefenseFunded=true,bool preferTowersFirst=false)
    {
        if(frontierName==null)return curtain;
        // Complete a usable firing position before spending stone along the curtain; once the first
        // climbable tower stands (or on Ring 1 seal), enforce: Gates -> Priority +2 Towers + Stairs -> C1 seal.
        var work=LayerRepairWork().Concat(frontierEarlyPost==null ? curtain : frontierEarlyPost.Concat(curtain)).ToList();
        bool prioritizeLookout=!fullDefenseFunded || preferTowersFirst || remainingPeace>0 && remainingPeace<=18000;
        var towers=work.Where(s=>CastleTowerMapper(s.Mapper) && s.Tries<6 &&
                (fullDefenseFunded || s.Mapper==LookoutTowerMapper))
            .OrderBy(s=>prioritizeLookout && s.Mapper==LookoutTowerMapper && !s.KeepPost ? 0 :
                prioritizeLookout && s.Mapper==LookoutTowerMapper ? 1 :
                s.Mapper==SquareTowerMapper ? 2 : 3)
            .ThenBy(s=>enemy!=null ? SupportDistance(s.X,s.Y,enemy.X,enemy.Y) : SupportDistance(s.X,s.Y,home.X,home.Y))
            .ThenBy(s=>SupportDistance(s.X,s.Y,home.X,home.Y)).ThenBy(s=>s.X).ThenBy(s=>s.Y).ToList();
        var first=towers.FirstOrDefault(s=>own.Any(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) &&
            Math.Abs(b.X-s.X)<=3 && Math.Abs(b.Y-s.Y)<=3) && work.Any(a=>a.Mapper==StairMapper &&
            SupportDistance(a.X,a.Y,s.X,s.Y)<=6 && !a.Confirmed && a.Tries<6)) ?? towers.FirstOrDefault(s=>!s.Confirmed) ?? towers.FirstOrDefault();
        bool ring1Mode=shared!=null && shared.Ring1Info!=null;
        if(first==null)return work
            .OrderBy(s=>LayerRepairSite(s) && IsStoneGateMapper(s.Mapper) ? 0 :
                LayerRepairSite(s) && s.Mapper==WallMapper && !s.TowerAccess ? 1 : 2)
            .ThenBy(s=>s.Tries>=6?1:0).ThenBy(s=>IsStoneGateMapper(s.Mapper)?0:1)
            .ThenBy(s=>IsCurtainBlockingTower(s)?0:1).ThenBy(s=>s.Tries);
        Func<Site,bool> isFirstCluster=s=>s==first ||
            (s.TowerAccess || s.Mapper==StairMapper) && SupportDistance(s.X,s.Y,first.X,first.Y)<=6;
        Func<Site,int> rank=s=>{
            if(s.Tries>=6)return 9;
            if(preferTowersFirst && s==first)return 0;
            if(preferTowersFirst && isFirstCluster(s))return s.Mapper==WallMapper?1:2;
            if(ring1Mode) {
                // Ring 1 Phase 1 build order: Gates -> Priority +2 Towers + Stairs -> C1 seal.
                if(IsStoneGateMapper(s.Mapper))return 1;
                if(CastleTowerMapper(s.Mapper))return s.Mapper==LookoutTowerMapper ? 2 : 3;
                if(s.TowerAccess)return 4;
                if(s.Mapper==StairMapper)return 5;
                return 6;
            }
            return s==first ? 0 :
                (s.TowerAccess || s.Mapper==StairMapper) && SupportDistance(s.X,s.Y,first.X,first.Y)<=6 ? s.Mapper==WallMapper?1:2 :
                IsStoneGateMapper(s.Mapper) ? 2 :
                IsCurtainBlockingTower(s) ? (s.Mapper==LookoutTowerMapper ? 3 : 4) :
                prioritizeLookout && s.Mapper==LookoutTowerMapper && !s.KeepPost ? 4 : CastleTowerMapper(s.Mapper) ? 5 : s.TowerAccess ? 6 : s.Mapper==StairMapper ? 7 : 8;
        };
        return work
            .OrderBy(s=>LayerRepairSite(s) && IsStoneGateMapper(s.Mapper) ? 0 :
                LayerRepairSite(s) && s.Mapper==WallMapper && !s.TowerAccess ? 1 : 2)
            .ThenBy(s=>preferTowersFirst && isFirstCluster(s)?0:1)
            .ThenBy(s=>ring1Mode ? 0 : (shared!=null && (IsStoneGateMapper(s.Mapper) || IsCurtainBlockingTower(s) || s.Mapper==WallMapper && !s.TowerAccess)?0:1))
            .ThenBy(rank).ThenBy(s=>s.Tries);
    }
    private bool FrontierAccessReady(Site access,List<Building> own)
    {
        if(frontierName==null || !access.TowerAccess && access.Mapper!=StairMapper)return true;
        var work=frontierEarlyPost==null ? curtain : frontierEarlyPost.Concat(curtain);
        var tower=work.Where(s=>CastleTowerMapper(s.Mapper) && SupportDistance(s.X,s.Y,access.X,access.Y)<=8)
            .OrderBy(s=>SupportDistance(s.X,s.Y,access.X,access.Y)).FirstOrDefault();
        return tower==null || own.Any(b=>b.Owner==seat && b.Type==TowerStructureForMapper(tower.Mapper) &&
            Math.Abs(b.X-tower.X)<=3 && Math.Abs(b.Y-tower.Y)<=3);
    }
    private bool GatePassageOpen(int gx,int gy,int mapper,int gateId,List<Building> buildings=null)
    {
        if(!IsStoneGateMapper(mapper) || !GameWorld.ContainsCoordinate(gx,gy))return false;
        int dx=IsEastWestGateMapper(mapper)?1:0,dy=1-dx;
        int half=GateFootprintHalf(mapper);
        int forward=dx==1?0x04:0x10,back=dx==1?0x40:0x01;
        // Native gatehouses keep path_connection_layer > 0 even when locked (or locked by an ally).
        // Require the standing gate footprint at the planned center/orientation and both reciprocal doorway links.
        // A lowered friendly drawbridge (STRUCT=49) immediately outside the gate (step == +/-(half+1)) is passable.
        for(int step=-(half+1);step<=half+1;step++) {
            int px=gx+dx*step,py=gy+dy*step;
            if(!GameWorld.ContainsCoordinate(px,py))return false;
            var t=layerTerrain(px,py);
            bool loweredBridge=Math.Abs(step)==half+1 && t.structure_layer!=0 && t.structure_layer!=gateId &&
                (t.logic_layer & TeamEnclosure.DrawbridgeRaisedLogicFlag)==0 &&
                buildings!=null && buildings.Any(b=>b.Id==t.structure_layer && b.Type==Drawbridge &&
                    (b.Owner==seat || alliedLords!=null && alliedLords.Contains(b.Owner) ||
                     shared!=null && shared.Keeps.Any(k=>k.Owner==b.Owner)) &&
                    (raisedDrawbridges==null || !raisedDrawbridges.ContainsKey(b.Id)));
            if(t.path_connection_layer<=0 || (t.logic_layer&MoatFlag)!=0 ||
                t.structure_layer!=0 && t.structure_layer!=gateId && !loweredBridge ||
                t.structure_layer!=gateId && TeamEnclosure.Wall(t))return false;
            if((step==-half || step==0 || step==half) && t.structure_layer!=gateId)return false;
            if(step<half+1 && (t.path_linkage_layer&forward)==0 || step>-(half+1) && (t.path_linkage_layer&back)==0)return false;
        }
        return true;
    }
    private static string GateSiteKey(int gx,int gy,int mapper)
    {
        return mapper+":"+gx+":"+gy;
    }
    private HashSet<string> ObservedOpenGates
    {
        get { return layerObservedOpenGates ?? (layerObservedOpenGates = new HashSet<string>()); }
    }
    private bool GateFootprintAligned(int gx,int gy,int mapper,int gateId)
    {
        if(!IsStoneGateMapper(mapper) || !GameWorld.ContainsCoordinate(gx,gy))return false;
        var read=layerTerrain ?? Terrain;
        int dx=IsEastWestGateMapper(mapper)?1:0,dy=1-dx;
        int half=GateFootprintHalf(mapper);
        int wrongMask=dx==1?(0x01|0x10):(0x04|0x40);
        for(int step=-half;step<=half;step+=half) {
            int px=gx+dx*step,py=gy+dy*step;
            if(!GameWorld.ContainsCoordinate(px,py) || read(px,py).structure_layer!=gateId)return false;
        }
        // Reject a gatehouse whose open passage links run along the perpendicular axis.
        int px1=gx+dy*half,py1=gy+dx*half,px2=gx-dy*half,py2=gy-dx*half;
        if(GameWorld.ContainsCoordinate(px1,py1) && read(px1,py1).structure_layer==gateId &&
            (read(px1,py1).path_linkage_layer & wrongMask)!=0)return false;
        if(GameWorld.ContainsCoordinate(px2,py2) && read(px2,py2).structure_layer==gateId &&
            (read(px2,py2).path_linkage_layer & wrongMask)!=0)return false;
        return true;
    }
    private bool LayerGateUsable(int gx,int gy,int mapper,List<Building> buildings)
    {
        int siteHalf=GateFootprintHalf(mapper);
        foreach(var b in buildings) {
            if(!(b.Owner==seat || alliedLords.Contains(b.Owner) ||
                shared!=null && shared.Keeps.Any(k=>k.Owner==b.Owner)))continue;
            if(!TeamEnclosure.Gate(b.Type) || closedWorkerGates.ContainsKey(b.Id))continue;
            int half=GateStructureHalf(b.Type);
            if(SupportDistance(b.X+half,b.Y+half,gx,gy)>1 && SupportDistance(b.X,b.Y,gx,gy)>siteHalf+1)continue;
            if(GatePassageOpen(gx,gy,mapper,b.Id,buildings)) {
                ObservedOpenGates.Add(GateSiteKey(gx,gy,mapper));
                return true;
            }
        }
        return false;
    }
    private bool GateStandingDefensively(int gx,int gy,int mapper,List<Building> buildings)
    {
        bool observedBefore=layerObservedOpenGates!=null && layerObservedOpenGates.Contains(GateSiteKey(gx,gy,mapper));
        int siteHalf=GateFootprintHalf(mapper);
        foreach(var b in buildings) {
            if(!(b.Owner==seat || alliedLords!=null && alliedLords.Contains(b.Owner) ||
                shared!=null && shared.Keeps.Any(k=>k.Owner==b.Owner)))continue;
            if(!TeamEnclosure.Gate(b.Type))continue;
            int half=GateStructureHalf(b.Type);
            if(SupportDistance(b.X+half,b.Y+half,gx,gy)>1 && SupportDistance(b.X,b.Y,gx,gy)>siteHalf+1)continue;
            if(!GateFootprintAligned(gx,gy,mapper,b.Id))continue;
            bool bridgeRaised=raisedDrawbridges!=null && raisedDrawbridges.Values.Any(rb=>
                SupportDistance(rb.X+2,rb.Y+2,gx,gy)<=siteHalf+4);
            bool standingWarMemberGate=!peaceActive && (b.Owner==seat ||
                shared!=null && shared.Keeps.Any(k=>k.Owner==b.Owner));
            if(closedWorkerGates!=null && closedWorkerGates.ContainsKey(b.Id) || bridgeRaised ||
                observedBefore || standingWarMemberGate)
                return true;
        }
        return false;
    }
    private bool Tier1GateStandingDefensively(int gx,int gy,int mapper,List<Building> buildings)
    {
        return GateStandingDefensively(gx,gy,mapper,buildings);
    }
    private static int CurtainSiteStoneCost(int mapper)
    {
        return (mapper==WallMapper || mapper==CrenelMapper) ? 1 :
            mapper==StairMapper ? 6 :
            mapper==SquareTowerMapper ? 35 :
            mapper==RoundTowerMapper ? 40 :
            IsLargeStoneGateMapper(mapper) ? TeamEnclosure.LargeGateStoneCost : TeamEnclosure.SmallGateStoneCost;
    }
    private bool IsTowerStanding(Site tower,List<Building> buildings)
    {
        if(tower==null || !CastleTowerMapper(tower.Mapper) || buildings==null)return false;
        int structType=TowerStructureForMapper(tower.Mapper);
        for(int i=0;i<buildings.Count;i++) {
            var b=buildings[i];
            if(b.Owner==seat && b.Type==structType &&
                Math.Abs(b.X-tower.X)<=3 && Math.Abs(b.Y-tower.Y)<=3)return true;
        }
        return false;
    }
    private bool IsCurtainBlockingTower(Site tower)
    {
        if(tower==null || !CastleTowerMapper(tower.Mapper))return false;
        if(shared!=null && (shared.IsOnBoundaryOutline(tower.X,tower.Y) ||
            shared.TowerCoversContourGap(tower.X,tower.Y,tower.Mapper,null,null)))return true;
        if(curtain!=null) {
            for(int i=0;i<curtain.Count;i++) {
                var w=curtain[i];
                if(w.Mapper==WallMapper && !w.TowerAccess && InTowerFootprint(w.X,w.Y,tower.X,tower.Y,tower.Mapper))
                    return true;
            }
        }
        return false;
    }
    private bool IsTowerFootprintClearToBuild(Site tower,Func<int,int,E.LogicDebugInfo> read,List<Building> buildings)
    {
        if(tower==null || !CastleTowerMapper(tower.Mapper) || read==null)return false;
        int lo=tower.Mapper==SquareTowerMapper || tower.Mapper==RoundTowerMapper ? -3 : -1;
        int hi=tower.Mapper==SquareTowerMapper || tower.Mapper==RoundTowerMapper ? 2 : 1;
        for(int dx=lo;dx<=hi;dx++)for(int dy=lo;dy<=hi;dy++) {
            int px=tower.X+dx,py=tower.Y+dy;
            if(!GameWorld.ContainsCoordinate(px,py))return false;
            var t=read(px,py);
            if(t.path_connection_layer<=0 || t.structure_layer!=0 || StandingWall(t))return false;
            if(!TeamEnclosure.IsBuildableTile(t))return false;
            if((t.logic_layer & TeamEnclosure.FarmPlotFlag)!=0 || TeamEnclosure.OnStandingFarmFootprint(buildings,px,py))return false;
        }
        return true;
    }
    private bool IsPeaceOutpostBlockedSite(Site site,List<Soldier> foes)
    {
        return peaceActive && site!=null && foes!=null && foes.Count>0 &&
            ClearanceHasEnemy(site.X,site.Y,site.Mapper,0,0,false,false,false,foes);
    }
    private bool IsTowerContestedByClearanceReadOnly(Site tower,List<Soldier> foes)
    {
        if(peaceActive || frontierName==null || tower==null)return false;
        int dynamicExtra=0;
        if(clearanceSectors!=null) {
            ClearanceSector sector;
            if(clearanceSectors.TryGetValue(ClearancePolicy.SectorKey(tower.X,tower.Y),out sector) && sector.Active) {
                if(sector.State!=ClearanceState.Clear)return true;
                dynamicExtra=sector.DynamicExtra;
            }
        }
        return ClearanceHasEnemy(tower.X,tower.Y,tower.Mapper,0,dynamicExtra,false,false,false,foes);
    }
    private bool IsGateContestedByClearanceReadOnly(TeamEnclosure.Site gate,List<Soldier> foes)
    {
        if(peaceActive || frontierName==null || gate==null)return false;
        int dynamicExtra=0;
        if(clearanceSectors!=null) {
            ClearanceSector sector;
            if(clearanceSectors.TryGetValue(ClearancePolicy.SectorKey(gate.X,gate.Y),out sector) && sector.Active) {
                if(sector.State!=ClearanceState.Clear && SupportDistance(gate.X,gate.Y,sector.FocusX,sector.FocusY)<=6)return true;
                dynamicExtra=sector.DynamicExtra;
            }
        }
        return ClearanceHasEnemy(gate.X,gate.Y,gate.Mapper,0,dynamicExtra,false,false,false,foes);
    }
    private bool IsTowerActivelyBuildableNext(Site tower,int tick,E.PlayStateReturnData* hud,List<Building> own,
        List<Building> buildings,List<Soldier> foes,bool immediateOnly,bool observedRepair,bool curtainDeferred,
        bool hasClimbableTower,int reserve,bool hasOtherCurtainWalls,Func<int,int,E.LogicDebugInfo> read,
        bool finalOuterRingGap=false)
    {
        if(tower==null || !CastleTowerMapper(tower.Mapper) || tower.Confirmed || tower.Tries>=6)return false;
        if(IsTowerStanding(tower,buildings))return false;
        if(immediateOnly && SupportDistance(tower.X,tower.Y,home.X,home.Y)>26)return false;
        if(CurtainSiteBlockedByResourceRoad(tower))return false;
        if(IsPeaceOutpostBlockedSite(tower,foes))return false;
        if(IsTowerContestedByClearanceReadOnly(tower,foes))return false;
        if(!IsTowerFootprintClearToBuild(tower,read,buildings))return false;
        // Keep a recently submitted tower placement reserved during the lockstep command settlement
        // window (even on the final gap or if stone just dropped before the entity appears) so
        // BuildCurtain never bricks its footprint or deletes its ForTower stair 20t after PlaceMapTool.
        bool inFlight=tower.Tries>0 && tower.LastAttempt>=0 && tick>=tower.LastAttempt &&
            tick-tower.LastAttempt<TowerPlacementInFlightWindow;
        if(inFlight)return true;
        if(!observedRepair && curtainDeferred && hasClimbableTower)return false;
        if(frontierName!=null && hud!=null && !LayerDefenseSiteFunded(tower,hud,own))return false;
        if(hud!=null) {
            int cost=CurtainSiteStoneCost(tower.Mapper);
            if(hud->resources[GoodStone]<cost+reserve)
                return hasOtherCurtainWalls && !finalOuterRingGap;
        }
        if(tower.Next>tick) {
            // While cooling down after an early transient attempt (e.g. a walking unit crossed the
            // footprint on Try #1), keep a funded clear-footprint tower reserved until repeated
            // failures prove the site unbuildable: Tries < 3 while other walls remain, or Tries < 2
            // on the final gap once the in-flight window has elapsed.
            if(hasOtherCurtainWalls && !finalOuterRingGap)return tower.Tries>0 && tower.Tries<3;
            return tower.Tries==1;
        }
        return true;
    }
    private HashSet<Site> ActiveReservedUnbuiltTowers(int tick,E.PlayStateReturnData* hud,List<Building> own,
        List<Building> buildings,List<Soldier> foes,bool immediateOnly,bool observedRepair,bool curtainDeferred,
        bool hasClimbableTower,int reserve,Func<int,int,E.LogicDebugInfo> read,
        bool? precomputedSharedUnderway=null,Dictionary<long,TeamEnclosure> ringLookup=null,
        Dictionary<TeamEnclosure,List<TeamEnclosure.Site>> ringGatesLookup=null,
        List<TeamEnclosure.Site> precomputedSharedGates=null)
    {
        var active=new HashSet<Site>();
        if(curtain==null)return active;
        // Check whether any buildable unbuilt curtain wall exists OUTSIDE every unbuilt tower's footprint.
        var unbuiltTowers=new List<Site>();
        for(int i=0;i<curtain.Count;i++) {
            var s=curtain[i];
            if(CastleTowerMapper(s.Mapper) && !s.Confirmed && s.Tries<6 && !IsTowerStanding(s,buildings))
                unbuiltTowers.Add(s);
        }
        if(unbuiltTowers.Count==0)return active;
        bool sharedUnderway=precomputedSharedUnderway ?? SharedTierWallsUnderway(read);
        bool hasOtherCurtainWalls=false;
        int totalRemainingWalls=0;
        for(int i=0;i<curtain.Count;i++) {
            var w=curtain[i];
            if(w.Mapper!=WallMapper || w.TowerAccess || w.Confirmed)continue;
            if(w.Tries>=6 || w.Next>tick)continue;
            if(immediateOnly && SupportDistance(w.X,w.Y,home.X,home.Y)>26)continue;
            var t=read(w.X,w.Y);
            if(StandingWall(t) || TeamEnclosure.NaturalBarrier(t) || t.structure_layer!=0 || t.path_connection_layer<=0)continue;
            if(!TeamEnclosure.IsBuildableTile(t))continue;
            if((t.logic_layer & TeamEnclosure.FarmPlotFlag)!=0 || TeamEnclosure.OnStandingFarmFootprint(buildings,w.X,w.Y))continue;
            if(IsPeaceOutpostBlockedSite(w,foes) || IsTowerContestedByClearanceReadOnly(w,foes))continue;
            if(FrontierResourceReserved(w.X,w.Y) || CurtainSiteBlockedByResourceRoad(w))continue;
            if(RepairWallWouldTrapInterior(w,buildings,sharedUnderway,ringLookup,ringGatesLookup))continue;
            if(CurtainWallBlockedByUnbuiltGate(w,buildings,observedRepair,foes,sharedUnderway,precomputedSharedGates))continue;
            if(previousPerimeters.Count>0 && RingContainingSite(w,ringLookup)==shared &&
                previousPerimeters.Any(p=>p.BlocksImmediateGateDoorway(w.X,w.Y,false)))continue;
            totalRemainingWalls++;
            bool insideAnyTower=false;
            for(int j=0;j<unbuiltTowers.Count;j++) {
                if(InTowerFootprint(w.X,w.Y,unbuiltTowers[j].X,unbuiltTowers[j].Y,unbuiltTowers[j].Mapper)) {
                    insideAnyTower=true; break;
                }
            }
            if(!insideAnyTower) hasOtherCurtainWalls=true;
        }
        bool finalOuterRingGap=previousPerimeters.Count>0 && sharedUnderway && totalRemainingWalls<=12;
        for(int i=0;i<unbuiltTowers.Count;i++) {
            var tower=unbuiltTowers[i];
            if(IsTowerActivelyBuildableNext(tower,tick,hud,own,buildings,foes,immediateOnly,observedRepair,
                curtainDeferred,hasClimbableTower,reserve,hasOtherCurtainWalls,read,finalOuterRingGap))
                active.Add(tower);
        }
        return active;
    }
    private bool CurtainWallBlockedByUnbuiltTower(Site site,List<Building> buildings,bool observedRepair,
        HashSet<Site> activeReservedTowers=null)
    {
        if(site==null || site.Mapper!=WallMapper || site.TowerAccess || observedRepair)return false;
        if(activeReservedTowers!=null) {
            foreach(var tower in activeReservedTowers)
                if(InTowerFootprint(site.X,site.Y,tower.X,tower.Y,tower.Mapper))return true;
            return false;
        }
        if(curtain!=null) {
            foreach(var tower in curtain) {
                if(!CastleTowerMapper(tower.Mapper) || tower.Confirmed || tower.Tries>=6)continue;
                if(IsTowerStanding(tower,buildings))continue;
                if(InTowerFootprint(site.X,site.Y,tower.X,tower.Y,tower.Mapper))return true;
            }
        }
        return false;
    }
    private bool DemoteUnbuildableTowerToCurtainWall(int tick,Site tower,List<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
    {
        if(shared==null || tower==null || !CastleTowerMapper(tower.Mapper) || IsTowerStanding(tower,buildings))return false;
        var post=shared.Sites.FirstOrDefault(s=>s.Mapper==tower.Mapper && s.X==tower.X && s.Y==tower.Y);
        if(post==null)return false;
        shared.Sites.RemoveAll(s=>s==post || s.ForTower==post);
        shared.RestoreContourWallsForRemovedTower(post,read);
        RefreshCurtain();
        // If restored contour wall sites land directly on destroyed-tower rubble (struct != 0, path == 0)
        // or unbuildable terrain, immediately route the curtain around the 1-3 tile rubble patch while
        // preserving TeamEnclosure.DeduplicateSites() so the ring seals cleanly without deadlocking.
        if(read!=null && buildings!=null) {
            int span=post.Mapper==LookoutTowerMapper ? 2 : 3;
            var rubbleWall=shared.Sites.FirstOrDefault(s=>s.Mapper==WallMapper && !s.TowerAccess &&
                Math.Abs(s.X-post.X)<=span && Math.Abs(s.Y-post.Y)<=span &&
                !StandingWall(read(s.X,s.Y)) && !TeamEnclosure.NaturalBarrier(read(s.X,s.Y)) &&
                (read(s.X,s.Y).structure_layer!=0 || read(s.X,s.Y).path_connection_layer<=0 ||
                 !TeamEnclosure.IsBuildableTile(read(s.X,s.Y))));
            if(rubbleWall!=null && BypassCurtain(tick,rubbleWall.X,rubbleWall.Y,buildings)) {
                RefreshCurtain();
                Log(tick,"Routed restored curtain around post-demotion rubble tile "+rubbleWall.X+","+rubbleWall.Y+" for removed tower "+tower.X+","+tower.Y+".");
            }
        }
        Log(tick,"Closing curtain wall across unbuildable tower site at "+tower.X+","+tower.Y+" (mapper "+tower.Mapper+") so castle seals cleanly.");
        if(wallPlanPath!=null && seat==shared.Keeps.Min(k=>k.Owner))PublishFrontierWall();
        return true;
    }
    private bool IsStairSiteFailedOrObstructed(Site site,Func<int,int,E.LogicDebugInfo> read,List<Building> buildings)
    {
        if(site==null || (site.Mapper!=StairMapper && !site.TowerAccess) || read==null)return false;
        if(site.Tries>=3)return true;
        if(site.Mapper==StairMapper) {
            int sdx=Math.Sign(site.EndX-site.X),sdy=Math.Sign(site.EndY-site.Y);
            int len=Math.Max(Math.Abs(site.EndX-site.X),Math.Abs(site.EndY-site.Y));
            if(len<=0 || Math.Abs(sdx)+Math.Abs(sdy)!=1)return true;
            for(int i=0;i<=len;i++) {
                int sx=site.X+i*sdx,sy=site.Y+i*sdy;
                if(!GameWorld.ContainsCoordinate(sx,sy))return true;
                var t=read(sx,sy);
                if(t.path_connection_layer<=0 || t.structure_layer!=0 || StandingWall(t) ||
                    (t.logic_layer & TeamEnclosure.FarmPlotFlag)!=0 ||
                    TeamEnclosure.OnStandingFarmFootprint(buildings,sx,sy))return true;
            }
            return false;
        }
        var wt=read(site.X,site.Y);
        return wt.path_connection_layer<=0 || wt.structure_layer!=0 ||
            (wt.logic_layer & TeamEnclosure.FarmPlotFlag)!=0 ||
            TeamEnclosure.OnStandingFarmFootprint(buildings,site.X,site.Y);
    }
    private bool TryRelocateFailedTowerStair(int tick,Site failedSite,List<Building> own,List<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read)
    {
        if(failedSite==null || (failedSite.Mapper!=StairMapper && !failedSite.TowerAccess) || read==null)return false;
        TeamEnclosure.Site post=null;
        if(shared!=null && shared.Sites!=null) {
            var match=shared.Sites.FirstOrDefault(s=>s.Mapper==failedSite.Mapper && s.X==failedSite.X && s.Y==failedSite.Y);
            if(match!=null)post=match.ForTower;
        }
        var workPool=frontierEarlyPost==null ? (IEnumerable<Site>)(curtain ?? Enumerable.Empty<Site>())
            : (curtain==null ? frontierEarlyPost : frontierEarlyPost.Concat(curtain));
        Site plannedTower=post!=null
            ? workPool.FirstOrDefault(s=>CastleTowerMapper(s.Mapper) && s.X==post.X && s.Y==post.Y)
            : workPool.Where(s=>CastleTowerMapper(s.Mapper) && SupportDistance(s.X,s.Y,failedSite.X,failedSite.Y)<=8)
                .OrderBy(s=>SupportDistance(s.X,s.Y,failedSite.X,failedSite.Y)).FirstOrDefault();
        Building standingTower=null;
        if(own!=null) {
            if(post!=null)
                standingTower=own.FirstOrDefault(b=>b.Owner==seat && b.Type==TowerStructureForMapper(post.Mapper) &&
                    Math.Abs(b.X-post.X)<=3 && Math.Abs(b.Y-post.Y)<=3);
            if(standingTower==null && plannedTower!=null)
                standingTower=own.FirstOrDefault(b=>b.Owner==seat && b.Type==TowerStructureForMapper(plannedTower.Mapper) &&
                    Math.Abs(b.X-plannedTower.X)<=3 && Math.Abs(b.Y-plannedTower.Y)<=3);
            if(standingTower==null)
                standingTower=own.Where(b=>b.Owner==seat && TeamEnclosure.Tower(b.Type) &&
                    SupportDistance(b.X,b.Y,failedSite.X,failedSite.Y)<=12)
                    .OrderBy(b=>SupportDistance(b.X,b.Y,failedSite.X,failedSite.Y)).FirstOrDefault();
        }
        int tMinX,tMaxX,tMinY,tMaxY,tcx,tcy;
        if(standingTower!=null) {
            int span=standingTower.Type==LookoutTower ? 2 : 5;
            tMinX=standingTower.X; tMaxX=standingTower.X+span;
            tMinY=standingTower.Y; tMaxY=standingTower.Y+span;
            tcx=(tMinX+tMaxX)/2; tcy=(tMinY+tMaxY)/2;
        } else if(post!=null) {
            int lo=post.Mapper==SquareTowerMapper || post.Mapper==RoundTowerMapper ? -3 : -1;
            int hi=post.Mapper==SquareTowerMapper || post.Mapper==RoundTowerMapper ? 2 : 1;
            tMinX=post.X+lo; tMaxX=post.X+hi; tMinY=post.Y+lo; tMaxY=post.Y+hi;
            tcx=post.X; tcy=post.Y;
        } else if(plannedTower!=null) {
            int lo=plannedTower.Mapper==SquareTowerMapper || plannedTower.Mapper==RoundTowerMapper ? -3 : -1;
            int hi=plannedTower.Mapper==SquareTowerMapper || plannedTower.Mapper==RoundTowerMapper ? 2 : 1;
            tMinX=plannedTower.X+lo; tMaxX=plannedTower.X+hi; tMinY=plannedTower.Y+lo; tMaxY=plannedTower.Y+hi;
            tcx=plannedTower.X; tcy=plannedTower.Y;
        } else {
            return false;
        }
        // Only skip relocation if a standing stair already directly connects to THIS tower's footprint
        // (never mistake a neighboring tower's stair 9-12 tiles away for this tower's access!).
        if(shared!=null && post!=null && shared.Sites.Any(s=>s.ForTower==post && s.Mapper==StairMapper &&
            TeamEnclosure.Stair(read(s.X,s.Y))))return false;
        Site curStair=failedSite.Mapper==StairMapper ? failedSite :
            workPool.FirstOrDefault(s=>s.Mapper==StairMapper && SupportDistance(s.X,s.Y,failedSite.X,failedSite.Y)<=2);
        var failedKeys=FailedTowerStairKeys;
        if(curStair!=null)
            failedKeys.Add(tcx+":"+tcy+":"+curStair.X+":"+curStair.Y+":"+curStair.EndX+":"+curStair.EndY);
        var foes=observedAllEnemyUnits ?? observedEnemyTroops;
        var ownOldAccess=new HashSet<int>();
        if(post!=null && shared!=null) {
            foreach(var s in shared.Sites.Where(p=>p.ForTower==post))
                ownOldAccess.Add(s.X*GameWorld.NativeWidth+s.Y);
        }
        bool found=false;
        int bestTier=int.MaxValue,bestFlat=int.MaxValue,bestPad=int.MaxValue,bestNeedsWall=int.MaxValue,bestKeepDist=int.MaxValue;
        int bestWlX=0,bestWlY=0,bestSdx=0,bestSdy=0;
        bool bestWlStanding=false;
        int[][] faces={ new[]{-1,0}, new[]{1,0}, new[]{0,-1}, new[]{0,1} };
        for(int f=0;f<faces.Length;f++) {
            int fdx=faces[f][0],fdy=faces[f][1];
            int count=fdx!=0 ? (tMaxY-tMinY+1) : (tMaxX-tMinX+1);
            for(int idx=0;idx<count;idx++) {
                int wlX=fdx<0 ? tMinX-1 : fdx>0 ? tMaxX+1 : tMinX+idx;
                int wlY=fdy<0 ? tMinY-1 : fdy>0 ? tMaxY+1 : tMinY+idx;
                if(!GameWorld.ContainsCoordinate(wlX,wlY))continue;
                if(shared!=null && shared.BlocksGateOutlet(wlX,wlY,true))continue;
                if(previousPerimeters!=null && previousPerimeters.Any(p=>p.BlocksGateOutlet(wlX,wlY,true)))continue;
                var wt=read(wlX,wlY);
                bool wlStanding=TeamEnclosure.SolidWall(wt) &&
                    (wt.wall_owner_layer+1==seat || alliedLords!=null && alliedLords.Contains(wt.wall_owner_layer+1));
                bool wlBuildable=TeamEnclosure.IsBuildableTile(wt) &&
                    !TeamEnclosure.OnStandingFarmFootprint(buildings,wlX,wlY) &&
                    !FrontierResourceReserved(wlX,wlY);
                if(!wlStanding && !wlBuildable)continue;
                if(!wlStanding && peaceActive && foes!=null && ClearanceHasEnemy(wlX,wlY,WallMapper,0,0,false,false,false,foes))continue;
                if(!wlStanding && curtain!=null) {
                    bool wlConflict=false;
                    for(int ci=0;ci<curtain.Count;ci++) {
                        var other=curtain[ci];
                        if(ownOldAccess.Contains(other.X*GameWorld.NativeWidth+other.Y))continue;
                        if(other==curStair || other==failedSite)continue;
                        if(other.Mapper==StairMapper && StairSiteCoversTile(other,wlX,wlY)) { wlConflict=true; break; }
                        if(other.TowerAccess && other.X==wlX && other.Y==wlY) { wlConflict=true; break; }
                    }
                    if(!wlConflict && shared!=null && shared.Sites!=null) {
                        for(int si=0;si<shared.Sites.Count;si++) {
                            var other=shared.Sites[si];
                            if(post!=null && other.ForTower==post)continue;
                            if(other.Mapper==StairMapper && TeamEnclosure.StairSiteCoversTile(other,wlX,wlY)) { wlConflict=true; break; }
                            if(other.TowerAccess && other.X==wlX && other.Y==wlY) { wlConflict=true; break; }
                        }
                    }
                    if(wlConflict)continue;
                }
                int[][] dirs={ new[]{fdx,fdy}, new[]{-fdy,fdx}, new[]{fdy,-fdx} };
                for(int d=0;d<dirs.Length;d++) {
                    int sdx=dirs[d][0],sdy=dirs[d][1];
                    int sx0=wlX+sdx,sy0=wlY+sdy;
                    int ex=wlX+6*sdx,ey=wlY+6*sdy;
                    int fx=wlX+7*sdx,fy=wlY+7*sdy;
                    string candKey=tcx+":"+tcy+":"+sx0+":"+sy0+":"+ex+":"+ey;
                    if(failedKeys.Contains(candKey))continue;
                    if(!GameWorld.ContainsCoordinate(sx0,sy0) || !GameWorld.ContainsCoordinate(ex,ey) || !GameWorld.ContainsCoordinate(fx,fy))continue;
                    int baseH=read(sx0,sy0).default_height_layer;
                    int maxDelta=0;
                    bool ok=true;
                    bool hitsCore=false;
                    for(int step=1;step<=6 && ok;step++) {
                        int sx=wlX+step*sdx,sy=wlY+step*sdy;
                        if(!GameWorld.ContainsCoordinate(sx,sy) ||
                            (sx>=tMinX && sx<=tMaxX && sy>=tMinY && sy<=tMaxY)) { ok=false; break; }
                        if(shared!=null && shared.BlocksGateOutlet(sx,sy,true)) { ok=false; break; }
                        if(previousPerimeters!=null && previousPerimeters.Any(p=>p.BlocksGateOutlet(sx,sy,true))) { ok=false; break; }
                        if(FrontierResourceReserved(sx,sy)) { ok=false; break; }
                        var st=read(sx,sy);
                        if(!TeamEnclosure.IsBuildableTile(st) || st.height_layer!=st.default_height_layer ||
                            TeamEnclosure.OnStandingFarmFootprint(buildings,sx,sy)) { ok=false; break; }
                        int delta=Math.Abs(st.default_height_layer-baseH);
                        if(delta>8) { ok=false; break; }
                        if(delta>maxDelta)maxDelta=delta;
                        if(peaceActive && foes!=null && ClearanceHasEnemy(sx,sy,StairMapper,0,0,false,false,false,foes)) { ok=false; break; }
                        if(curtain!=null) {
                            for(int ci=0;ci<curtain.Count;ci++) {
                                var other=curtain[ci];
                                if(ownOldAccess.Contains(other.X*GameWorld.NativeWidth+other.Y))continue;
                                if(other==curStair || other==failedSite)continue;
                                if(CastleTowerMapper(other.Mapper) && InTowerFootprint(sx,sy,other.X,other.Y,other.Mapper)) { ok=false; break; }
                                if(IsStoneGateMapper(other.Mapper) && SupportDistance(sx,sy,other.X,other.Y)<=3) { ok=false; break; }
                                if(other.Mapper==WallMapper && other.X==sx && other.Y==sy) { ok=false; break; }
                                if(other.Mapper==StairMapper && StairSiteCoversTile(other,sx,sy)) { ok=false; break; }
                            }
                        }
                        if(ok && shared!=null && shared.Sites!=null) {
                            for(int si=0;si<shared.Sites.Count;si++) {
                                var other=shared.Sites[si];
                                if(post!=null && (other==post || other.ForTower==post))continue;
                                if(CastleTowerMapper(other.Mapper) && InTowerFootprint(sx,sy,other.X,other.Y,other.Mapper)) { ok=false; break; }
                                if(IsStoneGateMapper(other.Mapper) && SupportDistance(sx,sy,other.X,other.Y)<=3) { ok=false; break; }
                                if(other.Mapper==WallMapper && other.X==sx && other.Y==sy) { ok=false; break; }
                                if(other.Mapper==StairMapper && TeamEnclosure.StairSiteCoversTile(other,sx,sy)) { ok=false; break; }
                            }
                        }
                        if(shared!=null && shared.Ring1Info!=null && shared.Ring1Info.CorePadTiles.Contains(sx*GameWorld.NativeWidth+sy))
                            hitsCore=true;
                    }
                    if(!ok)continue;
                    if(fx>=tMinX && fx<=tMaxX && fy>=tMinY && fy<=tMaxY)continue;
                    if(shared!=null && shared.BlocksGateOutlet(fx,fy,true))continue;
                    if(previousPerimeters!=null && previousPerimeters.Any(p=>p.BlocksGateOutlet(fx,fy,true)))continue;
                    if(FrontierResourceReserved(fx,fy))continue;
                    var ft=read(fx,fy);
                    if(ft.path_connection_layer<=0 || ft.structure_layer!=0 || TeamEnclosure.Wall(ft) ||
                        TeamEnclosure.NaturalBarrier(ft) || (ft.logic_layer & (TeamEnclosure.PlannedMoatFlag|TeamEnclosure.WetMoatFlag))!=0)continue;
                    if(shared!=null && shared.Ring1Info!=null && shared.Ring1Info.CorePadTiles.Contains(fx*GameWorld.NativeWidth+fy))
                        hitsCore=true;
                    bool landing3x3Clear=true;
                    for(int rx=-1;rx<=1 && landing3x3Clear;rx++)for(int ry=-1;ry<=1;ry++) {
                        int lx=fx+rx,ly=fy+ry;
                        if(!GameWorld.ContainsCoordinate(lx,ly)) { landing3x3Clear=false; break; }
                        var lt=read(lx,ly);
                        if(lt.path_connection_layer<=0 || lt.structure_layer!=0 || TeamEnclosure.Wall(lt) ||
                            TeamEnclosure.NaturalBarrier(lt) || (lt.logic_layer & (TeamEnclosure.PlannedMoatFlag|TeamEnclosure.WetMoatFlag))!=0) {
                            landing3x3Clear=false; break;
                        }
                    }
                    bool allInside=shared==null || (shared.ContainsInterior(sx0,sy0,0) && shared.ContainsInterior(ex,ey,0) && shared.ContainsInterior(fx,fy,0));
                    int tier=allInside ? (landing3x3Clear ? 0 : 1) : (landing3x3Clear ? 2 : 3);
                    int flat=maxDelta>0 ? 1 : 0;
                    int pad=hitsCore ? 1 : 0;
                    int needsWall=wlStanding ? 0 : 1;
                    int keepDist=home!=null ? SupportDistance(fx,fy,home.X+3,home.Y+3) : 0;
                    if(!found || tier<bestTier ||
                        tier==bestTier && (pad<bestPad ||
                        pad==bestPad && (flat<bestFlat ||
                        flat==bestFlat && (needsWall<bestNeedsWall ||
                        needsWall==bestNeedsWall && (keepDist<bestKeepDist ||
                        keepDist==bestKeepDist && (wlX<bestWlX || wlX==bestWlX && (wlY<bestWlY ||
                        wlY==bestWlY && (sdx<bestSdx || sdx==bestSdx && sdy<bestSdy)))))))) {
                        found=true;
                        bestTier=tier; bestPad=pad; bestFlat=flat; bestNeedsWall=needsWall; bestKeepDist=keepDist;
                        bestWlX=wlX; bestWlY=wlY; bestSdx=sdx; bestSdy=sdy; bestWlStanding=wlStanding;
                    }
                }
            }
        }
        if(!found)return false;
        int newSx=bestWlX+bestSdx,newSy=bestWlY+bestSdy,newEx=bestWlX+6*bestSdx,newEy=bestWlY+6*bestSdy;
        int oldX=curStair!=null ? curStair.X : failedSite.X, oldY=curStair!=null ? curStair.Y : failedSite.Y;
        if(shared!=null && post!=null) {
            shared.Sites.RemoveAll(s=>s.ForTower==post && (s.Mapper==StairMapper || s.TowerAccess));
            TeamEnclosure.Site newAccess=null;
            if(!bestWlStanding && !shared.Sites.Any(s=>s.Mapper==WallMapper && s.X==bestWlX && s.Y==bestWlY)) {
                newAccess=new TeamEnclosure.Site{X=bestWlX,Y=bestWlY,Mapper=WallMapper,TowerAccess=true,ForTower=post};
                shared.Sites.Add(newAccess);
            }
            TeamEnclosure.Site newStair=shared.Sites.FirstOrDefault(s=>s.Mapper==StairMapper && s.X==newSx && s.Y==newSy);
            if(newStair!=null) {
                newStair.EndX=newEx; newStair.EndY=newEy; newStair.ForTower=post;
            } else {
                newStair=new TeamEnclosure.Site{X=newSx,Y=newSy,EndX=newEx,EndY=newEy,Mapper=StairMapper,ForTower=post};
                shared.Sites.Add(newStair);
            }
            shared.DeduplicateSites();
            shared.ReserveStairAccess(newAccess,newStair);
            RefreshCurtain();
            if(wallPlanPath!=null && seat==shared.Keeps.Min(k=>k.Owner))PublishFrontierWall();
        } else {
            var targetList=frontierEarlyPost!=null && frontierEarlyPost.Contains(failedSite) ? frontierEarlyPost : curtain;
            if(targetList==null)return false;
            if(curStair!=null)targetList.Remove(curStair);
            if(failedSite.TowerAccess)targetList.Remove(failedSite);
            if(!bestWlStanding && !targetList.Any(s=>s.Mapper==WallMapper && s.X==bestWlX && s.Y==bestWlY))
                targetList.Add(new Site{X=bestWlX,Y=bestWlY,Mapper=WallMapper,TowerAccess=true});
            var existingLocalStair=targetList.FirstOrDefault(s=>s.Mapper==StairMapper && s.X==newSx && s.Y==newSy);
            if(existingLocalStair!=null) {
                existingLocalStair.EndX=newEx; existingLocalStair.EndY=newEy;
                existingLocalStair.Tries=0; existingLocalStair.Next=0; existingLocalStair.Confirmed=false;
            } else {
                targetList.Add(new Site{X=newSx,Y=newSy,EndX=newEx,EndY=newEy,Mapper=StairMapper});
            }
        }
        Log(tick,"Relocated failed tower stair from "+oldX+","+oldY+" to "+newSx+","+newSy+"->"+newEx+","+newEy+" (alternate-side fallback).");
        return true;
    }
    private bool SharedTierWallsUnderway(Func<int,int,E.LogicDebugInfo> read)
    {
        if(shared==null || shared.Sites==null || read==null)return false;
        int total=0, standing=0;
        for(int i=0;i<shared.Sites.Count;i++) {
            var s=shared.Sites[i];
            if(s.Mapper!=WallMapper || s.TowerAccess)continue;
            total++;
            var t=read(s.X,s.Y);
            if(StandingWall(t) && IsFriendlyWallOwner(t.wall_owner_layer+1))
                standing++;
        }
        int threshold=Math.Min(16,Math.Max(1,total/4));
        return standing>=threshold;
    }
    private bool IsRedundantFailedGate(TeamEnclosure ring,TeamEnclosure.Site g,List<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read,bool allowDefensiveClosed)
    {
        if(ring==null || ring.Sites==null || g==null || !IsStoneGateMapper(g.Mapper))return false;
        if(LayerGatePresent(LocalSite(g),buildings))return false;
        bool hasOtherWorking=ring.Sites.Any(o=>o!=g && IsStoneGateMapper(o.Mapper) && o.DividerSite==g.DividerSite &&
            (LayerGateUsable(o.X,o.Y,o.Mapper,buildings) ||
             (allowDefensiveClosed && GateStandingDefensively(o.X,o.Y,o.Mapper,buildings))));
        if(!hasOtherWorking)return false;
        bool failedCurtain=curtain!=null && curtain.Any(c=>IsStoneGateMapper(c.Mapper) && c.X==g.X && c.Y==g.Y && c.Tries>=6);
        bool rubbleBlocked=read!=null && read(g.X,g.Y).structure_layer!=0;
        return failedCurtain || rubbleBlocked;
    }
    private bool DemoteRedundantFailedGateToCurtainWall(int tick,TeamEnclosure.Site gate,List<Building> buildings,
        Func<int,int,E.LogicDebugInfo> read)
    {
        if(shared==null || shared.Sites==null || gate==null || !IsStoneGateMapper(gate.Mapper) || gate.DividerSite)return false;
        if(LayerGatePresent(LocalSite(gate),buildings))return false;
        int half=GateFootprintHalf(gate.Mapper);
        bool ew=IsEastWestGateMapper(gate.Mapper);
        shared.Sites.Remove(gate);
        for(int d=-half;d<=half;d++) {
            int wx=ew ? gate.X : gate.X+d;
            int wy=ew ? gate.Y+d : gate.Y;
            if(!GameWorld.ContainsCoordinate(wx,wy))continue;
            if(read!=null && TeamEnclosure.NaturalBarrier(read(wx,wy)))continue;
            if(!shared.Sites.Any(s=>s.Mapper==WallMapper && !s.TowerAccess && s.X==wx && s.Y==wy)) {
                var wallSite=new TeamEnclosure.Site {
                    X=wx, Y=wy, Mapper=WallMapper,
                    BeltRole=shared.BeltInfo!=null ? CastlePlanScratch.RoleCourse1 : (byte)0
                };
                shared.Sites.Add(wallSite);
                if(shared.BeltInfo!=null) {
                    int key=wx*GameWorld.NativeWidth+wy;
                    if(shared.BeltInfo.Course1Tiles.Add(key)) shared.BeltInfo.Course1Sites.Add(wallSite);
                    shared.BeltInfo.MasonryTiles.Add(key);
                    shared.BeltInfo.RoleByKey[key]=CastlePlanScratch.RoleCourse1;
                }
            }
        }
        shared.DeduplicateSites();
        RefreshCurtain();
        if(read!=null && buildings!=null) {
            var rubbleWall=shared.Sites.FirstOrDefault(s=>s.Mapper==WallMapper && !s.TowerAccess &&
                Math.Abs(s.X-gate.X)<=half && Math.Abs(s.Y-gate.Y)<=half &&
                !StandingWall(read(s.X,s.Y)) && !TeamEnclosure.NaturalBarrier(read(s.X,s.Y)) &&
                (read(s.X,s.Y).structure_layer!=0 || read(s.X,s.Y).path_connection_layer<=0 ||
                 !TeamEnclosure.IsBuildableTile(read(s.X,s.Y))));
            if(rubbleWall!=null && BypassCurtain(tick,rubbleWall.X,rubbleWall.Y,buildings))
                RefreshCurtain();
        }
        Log(tick,"Demoted redundant failed gate at "+gate.X+","+gate.Y+" to curtain walls so Ring "+ringStage+" seals cleanly.");
        if(wallPlanPath!=null && seat==shared.Keeps.Min(k=>k.Owner))PublishFrontierWall();
        return true;
    }
    private bool CurtainWallBlockedByUnbuiltGate(Site site,List<Building> buildings,bool observedRepair,
        List<Soldier> clearanceFoes=null,bool? precomputedSharedUnderway=null,List<TeamEnclosure.Site> precomputedSharedGates=null)
    {
        if(shared==null || site.Mapper!=WallMapper || site.TowerAccess)return false;
        var allGates=precomputedSharedGates ?? shared.Sites.Where(g=>IsStoneGateMapper(g.Mapper)).ToList();
        var unbuiltAll=allGates.Where(g=>!LayerGateUsable(g.X,g.Y,g.Mapper,buildings)).ToList();
        if(unbuiltAll.Count==0)return false;
        var read=layerTerrain ?? Terrain;
        // On Ring 1, or on Ring 2/3 once wall construction is already underway (e.g. Crater Lake finishing
        // its final Ring 2 walls), never let a standing aligned defensively-closed gate or raised
        // drawbridge freeze sealing; keep brand-new Tier 2 crossing holdback intact before Tier 2 walls begin.
        bool allowDefensiveClosed=previousPerimeters.Count==0 || (precomputedSharedUnderway ?? SharedTierWallsUnderway(read));
        // Protect every truly unbuilt (not standing) gate's own aperture footprint regardless of Clearance
        // state, without freezing walls abutting an already-standing gatehouse (or a redundant-failed outer-ring gate)!
        if(unbuiltAll.Any(g=>!LayerGatePresent(LocalSite(g),buildings) &&
            (previousPerimeters.Count==0 || !IsRedundantFailedGate(shared,g,buildings,read,allowDefensiveClosed)) &&
            SupportDistance(site.X,site.Y,g.X,g.Y)<=GateFootprintHalf(g.Mapper)+1))return true;
        var unbuilt=unbuiltAll.Where(g=>g.DividerSite==site.DividerSite).ToList();
        if(unbuilt.Count==0)return false;
        // Per-sector Clearance FSM: a gate paused by enemies in its contested sector must NOT freeze
        // uncontested walls on opposite faces of the castle (RepairWallWouldTrapInterior still guards final trap).
        var foes=clearanceFoes ?? observedAllEnemyUnits ?? observedEnemyTroops;
        var nonContestedUnbuilt=unbuilt.Where(g=>!IsGateContestedByClearanceReadOnly(g,foes)).ToList();
        if(nonContestedUnbuilt.Count==0) {
            // Every unbuilt gate is currently Clearance-contested; only pause walls in the same contested sector.
            return unbuilt.Any(g=>ClearancePolicy.SectorKey(site.X,site.Y)==ClearancePolicy.SectorKey(g.X,g.Y));
        }
        var blocking=allowDefensiveClosed
            ? nonContestedUnbuilt.Where(g=>!GateStandingDefensively(g.X,g.Y,g.Mapper,buildings)).ToList()
            : nonContestedUnbuilt;
        if(blocking.Count==0)return false;
        if(observedRepair)return false;
        var required=blocking.Where(g=>!IsRedundantFailedGate(shared,g,buildings,read,allowDefensiveClosed)).ToList();
        if(required.Count==0)return false;
        // Tier 2+ (outer ring) requires all non-contested, buildable planned replacement gates of the
        // same kind to stand before closing wall crossings, without deadlocking on closed/destroyed gates.
        if(previousPerimeters.Count>0) {
            return true;
        }
        if(curtain!=null && curtain.Any(g=>IsStoneGateMapper(g.Mapper) &&
            required.Any(r=>r.X==g.X && r.Y==g.Y && r.Mapper==g.Mapper)))
            return true;
        return required.Any(g=>shared.SameBoundarySide(site.X,site.Y,g.X,g.Y));
    }
    private bool CurtainSiteBlockedByResourceRoad(Site site)
    {
        if(shared==null || site.Mapper==WallMapper || IsStoneGateMapper(site.Mapper))return false;
        if(site.Mapper==StairMapper) {
            int sx=Math.Sign(site.EndX-site.X),sy=Math.Sign(site.EndY-site.Y);
            int len=Math.Max(Math.Abs(site.EndX-site.X),Math.Abs(site.EndY-site.Y));
            for(int i=0;i<=len;i++)if(FrontierResourceReserved(site.X+i*sx,site.Y+i*sy))return true;
            return false;
        }
        return FrontierResourceReserved(site.X,site.Y);
    }
    private bool CurtainAccessBlocksInnerOutlet(Site site)
    {
        if(shared==null || previousPerimeters.Count==0)return false;
        if(site.Mapper==WallMapper && site.TowerAccess)
            return previousPerimeters.Any(p=>p.BlocksGateOutlet(site.X,site.Y,true));
        if(site.Mapper==StairMapper) {
            int sx=Math.Sign(site.EndX-site.X),sy=Math.Sign(site.EndY-site.Y);
            int len=Math.Max(Math.Abs(site.EndX-site.X),Math.Abs(site.EndY-site.Y));
            for(int i=0;i<=len;i++) {
                int px=site.X+i*sx,py=site.Y+i*sy;
                if(previousPerimeters.Any(p=>p.BlocksGateOutlet(px,py,true)))return true;
            }
        }
        return false;
    }
    private HashSet<int> observedTeamAllies;

    private bool IsFriendlyWallOwner(int owner, E.PlayStateReturnData* hud = null)
    {
        if (owner < 1 || owner > 8) return false;
        if (owner == seat) return true;
        if (shared != null && shared.Keeps != null && shared.Keeps.Any(k => k.Owner == owner))
            return true;
        if (opponents != null && Opposes(owner)) return false;
        if (hud != null && seat >= 1 && seat <= 8 && hud->teams[seat - 1] > 0) {
            int myTeam = hud->teams[seat - 1];
            if (hud->teams[owner - 1] == myTeam) {
                if (observedTeamAllies == null) observedTeamAllies = new HashSet<int>();
                observedTeamAllies.Add(owner);
                return true;
            }
            return false;
        }
        if (alliedLords != null && alliedLords.Contains(owner)) return true;
        if (observedTeamAllies != null && observedTeamAllies.Contains(owner)) return true;
        if (frontierBuilders != null && frontierBuilders.Contains(owner)) return true;
        return false;
    }

    private void SyncAlliedOwnersToEnclosure(TeamEnclosure ring, E.PlayStateReturnData* hud = null)
    {
        if (ring == null) return;
        var friendly = new HashSet<int>();
        for (int owner = 1; owner <= 8; owner++) {
            if (IsFriendlyWallOwner(owner, hud))
                friendly.Add(owner);
        }
        ring.SetAlliedOwners(friendly);
    }

    private Dictionary<int, int> BuildFriendlyFortOwners(List<Building> buildings, E.PlayStateReturnData* hud = null)
    {
        if (shared == null) return null;
        var map = new Dictionary<int, int>();
        if (buildings == null) return map;
        for (int i = 0; i < buildings.Count; i++) {
            var b = buildings[i];
            if (b != null && (TeamEnclosure.Gate(b.Type) || TeamEnclosure.Tower(b.Type)) &&
                IsFriendlyWallOwner(b.Owner, hud))
                map[b.Id] = b.Owner;
        }
        return map;
    }

    private void FinalizePerimeterEnclosure(int tick, List<Building> buildings)
    {
        FinalizePerimeterEnclosure(tick, buildings, null);
    }

    private void FinalizePerimeterEnclosure(int tick, List<Building> buildings, E.PlayStateReturnData* hud)
    {
        if (shared == null || curtain == null || drawing != null) return;
        SyncAlliedOwnersToEnclosure(shared, hud);
        var read = layerTerrain ?? Terrain;
        bool complete = shared.IsClosed(buildings, read);
        if (complete && (shared.PlanStage >= 2 || shared.BeltInfo != null))
            complete = shared.LayerSealed(buildings, read);
        if (complete && !enclosed) {
            var friendlyForts = BuildFriendlyFortOwners(buildings, hud);
            var contributions = new Dictionary<int, int>();
            foreach (var wallSite in curtain.Where(p => p.Mapper == WallMapper && !p.TowerAccess)) {
                var tile = read(wallSite.X, wallSite.Y);
                int owner = 0;
                if (!friendlyForts.TryGetValue(tile.structure_layer, out owner) && StandingWall(tile))
                    owner = tile.wall_owner_layer + 1;
                if (owner != 0 && IsFriendlyWallOwner(owner, hud)) {
                    contributions[owner] = Count(contributions, owner) + 1;
                    ObserveLayerSite(wallSite);
                    wallSite.Confirmed = true;
                } else if (TeamEnclosure.NaturalBarrier(tile)) {
                    wallSite.Confirmed = true;
                } else {
                    wallSite.Confirmed = false;
                    wallSite.Next = tick;
                    complete = false;
                }
            }
            if (complete) Log(tick, "Assigned perimeter complete around " + shared.Keeps.Count + " keeps. Standing perimeter tiles by seat: " +
                String.Join(", ", contributions.OrderBy(pair => pair.Key).Select(pair => pair.Key + "=" + pair.Value)) + ".");
        }
        enclosed = complete;
    }

    private bool BuildCurtain(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings,bool immediateOnly)
    {
        if (tick<600 || tick<nextCurtainBuild || drawing!=null || Count(counts,Market)==0 && !NeedsLayerRepair(buildings)) return false;
        EnsureEarlyFiringPost(tick,own);
        FinalizePerimeterEnclosure(tick,buildings,hud);
        var friendlyForts=BuildFriendlyFortOwners(buildings,hud);
        if(shared!=null && !enclosed && tick%6000==0) {
            var pending=curtain.Where(s=>s.Mapper==WallMapper && !s.Confirmed).ToList();
            if(pending.Count>0) Log(tick,"Team walls awaiting construction: "+pending.Count+", stone "+hud->resources[GoodStone]+
                ", first sites "+String.Join(" ",pending.Take(3).Select(s=>s.X+","+s.Y+" ("+s.Tries+" attempts)"))+".");
        }
        bool initialBreach=HasObservedLayerBreach(buildings);
        // Peace Boom (P0): freeze masonry/towers/gates (0 stone spent on walls while rem > FortifyLead).
        if(!initialBreach && IsPeaceEcoBoom(hud)) return false;
        var read=layerTerrain ?? Terrain;
        int remainingPeace=peaceActive ? peaceEndClock-hud->game_time : 0;
        bool hasClimbableTower=HasCompletedClimbableTower(own);
        bool fullDefenseFunded=LayerOptionalDefenseFunded(hud,own);
        var stairCells=CurtainStairCells();
        bool curtainWallStarted=CurtainWallStarted(read,stairCells);
        int unbuiltGates=curtain.Count(s=>IsStoneGateMapper(s.Mapper) && !s.Confirmed && !LayerGatePresent(s,buildings));
        int unbuiltWalls=curtain.Count(s=>s.Mapper==WallMapper && !s.TowerAccess && !s.Confirmed &&
            !stairCells.Contains(s.X*GameWorld.NativeWidth+s.Y) &&
            !StandingWall(read(s.X,s.Y)) && !TeamEnclosure.NaturalBarrier(read(s.X,s.Y)));
        int baseReserve=frontierName!=null && !initialBreach ? CastleServicePolicy.StoneReserve(own.Any(b=>b.Type==StoneBarracks)) : 0;
        bool curtainDeferred=CurtainWallStartDeferred(frontierName!=null,peaceActive,remainingPeace,initialBreach,
            curtainWallStarted,Math.Max(0,hud->resources[GoodStone]-baseReserve),unbuiltGates,unbuiltWalls,
            own.Count(b=>b.Type==Stockpile));
        bool preferTowersFirst=frontierName!=null && !hasClimbableTower;
        bool sharedUnionThrottled=IsSharedUnionCurtainThrottled(tick,hud,false);
        bool ring2Throttled=IsRing2CurtainThrottled(hud,false,true);
        bool ring3Throttled=IsRing3CurtainThrottled(hud,false,true);
        bool isRing3Stage=shared!=null && Math.Max(ringStage,shared.PlanStage)>=3;
        bool sharedUnderway=SharedTierWallsUnderway(read);
        var ringLookup=BuildCurtainRingLookup();
        var ringGatesLookup=new Dictionary<TeamEnclosure,List<TeamEnclosure.Site>>();
        var sharedGates=shared!=null && shared.Sites!=null
            ? shared.Sites.Where(g=>IsStoneGateMapper(g.Mapper)).ToList()
            : null;
        if(shared!=null && sharedGates!=null)ringGatesLookup[shared]=sharedGates;
        var clearanceFoes=observedAllEnemyUnits ?? observedEnemyTroops;
        var activeReservedTowers=ActiveReservedUnbuiltTowers(tick,hud,own,buildings,clearanceFoes,
            immediateOnly,initialBreach,curtainDeferred,hasClimbableTower,baseReserve,read,
            sharedUnderway,ringLookup,ringGatesLookup,sharedGates);
        // Sealed Ring 2 CRENAL=26 priority window: before Ring 3 consumes stone on non-repair masonry,
        // mount up to 12 enemy-facing CRENAL=26 battlements on sealed Ring 2 when stone >= 25 & threat < 4
        // (never delaying observed Ring 1 / Ring 2 breach repairs!).
        if(isRing3Stage && !initialBreach && !immediateOnly &&
            TryPlaceSealedRing2PriorityCrenel(tick,hud,own,buildings,clearanceFoes,read))
            return true;
        var orderedWork=FrontierCurtainWork(own,remainingPeace,fullDefenseFunded,preferTowersFirst).ToList();
        // On Ring 3+, rotate non-repair plain wall evaluation order so the per-tick scan cap
        // covers the full outer perimeter fairly without O(N^2) per-tick wall scans.
        int ring3PlainWallCount=0;
        if(isRing3Stage && !ring3Throttled && orderedWork.Count>Ring3MaxSitesScannedPerTick) {
            var r3WallIndices=new List<int>();
            for(int wi=0;wi<orderedWork.Count;wi++) {
                var ws=orderedWork[wi];
                if(ws.Mapper==WallMapper && !ws.TowerAccess && !LayerRepairSite(ws) &&
                    RingContainingSite(ws,ringLookup)==shared)
                    r3WallIndices.Add(wi);
            }
            ring3PlainWallCount=r3WallIndices.Count;
            if(ring3PlainWallCount>Ring3MaxSitesScannedPerTick) {
                int shift=((ring3ScanCursor % ring3PlainWallCount)+ring3PlainWallCount) % ring3PlainWallCount;
                if(shift!=0) {
                    var snapshot=new Site[ring3PlainWallCount];
                    for(int i=0;i<ring3PlainWallCount;i++)snapshot[i]=orderedWork[r3WallIndices[i]];
                    for(int i=0;i<ring3PlainWallCount;i++)orderedWork[r3WallIndices[i]]=snapshot[(i+shift)%ring3PlainWallCount];
                }
            }
        }
        int ring3PlainWallsEvaluated=0;
        // Prioritize actionable observed breaches first; if every breached site is obstructed,
        // paused by enemy proximity, or cooling down after repeated failed repairs, fall through
        // to finish sealing unbuilt curtain walls/gates.
        bool enemyPausedBreach=false;
        for(int pass=0;pass<(initialBreach ? 2 : 1);pass++) {
            bool observedBreach=pass==0 && initialBreach;
            bool sealingFallback=pass==1;
            foreach(var site in orderedWork) {
                bool observedRepair=LayerRepairSite(site) && (site.Mapper==WallMapper && !site.TowerAccess || IsStoneGateMapper(site.Mapper));
                if(observedBreach && !observedRepair)continue;
                int mapper=site.Mapper;
                bool wall=mapper==WallMapper;
                bool crenel=mapper==CrenelMapper;
                if(sealingFallback && (observedRepair || !(wall && !site.TowerAccess || IsStoneGateMapper(mapper) ||
                    CastleTowerMapper(mapper) && activeReservedTowers.Contains(site))))continue;
                if(site.Next>tick && (!observedRepair || site.Tries>=2)) continue;
                if(immediateOnly && (SupportDistance(site.X,site.Y,home.X,home.Y)>26 ||
                    wall && !site.TowerAccess))continue;
                var siteRing=RingContainingSite(site,ringLookup);
                bool siteInShared=shared!=null && siteRing==shared;
                // Wartime Ring 2 rush/stone-drain throttle: while solo Ring 2 is unsealed in wartime
                // (!peaceActive), require minimum military stability (ownArmy >= 35, threat < 4, stone >= 30)
                // before spending stone/builder cycles on non-repair Ring 2 masonry; never throttles
                // peacetime Ring 2, Ring 1 sealing/repairs, or already-sealed Ring 2 breach repairs.
                if(ring2Throttled && !observedRepair && siteInShared)
                    continue;
                bool isRing3PlainExpansion=isRing3Stage && !observedRepair && siteInShared && wall && !site.TowerAccess;
                if(isRing3PlainExpansion && ring3PlainWallsEvaluated>=Ring3MaxSitesScannedPerTick)continue;
                var tile=read(site.X,site.Y);
                bool exists=mapper==StairMapper ? TeamEnclosure.Stair(tile) :
                    crenel ? OwnCrenel(tile,seat) :
                    wall ? (shared==null ? StandingWall(tile) :
                    TeamEnclosure.Wall(tile) && IsFriendlyWallOwner(tile.wall_owner_layer+1,hud) || friendlyForts.ContainsKey(tile.structure_layer)) :
                    CastleTowerMapper(mapper) ? own.Any(b=>b.Type==TowerStructureForMapper(mapper) && Math.Abs(b.X-site.X)<=3 && Math.Abs(b.Y-site.Y)<=3) : LayerGatePresent(site,buildings);
                if (exists) {
                    if(!site.Confirmed && (!wall || !curtain.Any(s=>s.Mapper==WallMapper && s.Confirmed)))
                        Log(tick,(crenel?"Crenellation":wall?"Wall":CastleTowerMapper(mapper)?"Tower":mapper==StairMapper?"Stairs":"Gatehouse")+" standing at "+site.X+","+site.Y);
                    if(IsStoneGateMapper(mapper))LayerGateUsable(site.X,site.Y,mapper,buildings);
                    ObserveLayerSite(site);site.Confirmed=true; site.Tries=0; site.Next=tick+1200; continue;
                }
                if(wall && !site.TowerAccess && TeamEnclosure.NaturalBarrier(tile)) {
                    site.Confirmed=true; site.Tries=0; site.Next=tick+1200; continue;
                }
                site.Confirmed=false;
                // 2v2 Shared-Union wartime defense throttle: while under-garrisoned (< 25 troops) or under
                // active close threat on own keep, defer non-repair outer union masonry so Seat 2 builds
                // troops and survives while preserving Ring 1 / observed breach repairs.
                if(sharedUnionThrottled && !observedRepair && siteInShared)
                    continue;
                // Wartime Ring 3 army-readiness throttle: require healthy army (>= 45), low threat (< 4),
                // and stone buffer (>= 40) before spending builder cycles on Ring 3 expansion while never
                // blocking Ring 1/2 sealing or observed breach repairs.
                if(ring3Throttled && !observedRepair && siteInShared)
                    continue;
                if(isRing3PlainExpansion)ring3PlainWallsEvaluated++;
                // Alternate-side stair fallback: if a tower stair failed >= 3 times or its 6-tile run is
                // physically obstructed, relocate to an alternate valid adjacent interior/side stair tile
                // so artillery towers never lock at firstAccess: None.
                if(frontierName!=null && (mapper==StairMapper || site.TowerAccess) &&
                    FrontierAccessReady(site,own) && IsStairSiteFailedOrObstructed(site,read,buildings)) {
                    if(TryRelocateFailedTowerStair(tick,site,own,buildings,read)) {
                        nextCurtainBuild=tick+10;
                        return false;
                    }
                }
                // During PeaceActive, do NOT deadlock P1 fortification via Clearance FSM pauses over
                // unattackable peace-time map outposts (with 0 troops). Respect native R=15.0 refusal
                // cleanly via gate shift, wall bypass, stair relocation, or cooldown/blacklist.
                if(frontierName!=null && IsPeaceOutpostBlockedSite(site,clearanceFoes)) {
                    if(IsStoneGateMapper(mapper) && !site.DividerSite && shared!=null && !observedRepair) {
                        int shiftedX,shiftedY;
                        if(shared.TryShiftBlockedGate(site.X,site.Y,mapper,buildings,read,
                            (cx,cy)=>ClearanceHasEnemy(cx,cy,mapper,0,0,false,false,false,clearanceFoes),out shiftedX,out shiftedY)) {
                            RefreshCurtain();
                            if(wallPlanPath!=null && seat==shared.Keeps.Min(k=>k.Owner))PublishFrontierWall();
                            Log(tick,"Shifted peace-outpost blocked gate from "+site.X+","+site.Y+" to "+shiftedX+","+shiftedY+".");
                            nextCurtainBuild=tick+10;
                            return false;
                        }
                        site.Tries++;
                        site.Next=tick+360;
                        continue;
                    }
                    if(wall && !site.TowerAccess && siteInShared) {
                        if(tick>=nextBypass && !IsBypassTileCooling(tick,site.X,site.Y) && CanInvokeBypassThisTick(tick)) {
                            if(BypassCurtain(tick,site.X,site.Y,buildings)) {
                                Log(tick,"Bypassing wall around peace-outpost blocked tile "+site.X+","+site.Y+".");
                                RefreshCurtain();
                                nextBypass=tick+180;
                                nextCurtainBuild=tick+10;
                                return false;
                            }
                            nextBypass=tick+180;
                        }
                        site.Tries++;
                        site.Next=tick+(site.Tries>=6 ? 3600 : 1200);
                        continue;
                    }
                    if(mapper==StairMapper || site.TowerAccess) {
                        site.Tries++;
                        if(site.Tries>=3 && TryRelocateFailedTowerStair(tick,site,own,buildings,read)) {
                            nextCurtainBuild=tick+10;
                            return false;
                        }
                        site.Next=tick+360;
                        continue;
                    }
                    site.Tries++;
                    site.Next=tick+1200;
                    continue;
                }
                bool onStandingFarm = wall && ((tile.logic_layer & TeamEnclosure.FarmPlotFlag) != 0 ||
                    TeamEnclosure.OnStandingFarmFootprint(buildings, site.X, site.Y));
                bool wallTerrainUnbuildable = wall && !site.TowerAccess &&
                    !TeamEnclosure.NaturalBarrier(tile) &&
                    (tile.structure_layer != 0 || tile.path_connection_layer <= 0 || onStandingFarm ||
                     StandingWall(tile) || !TeamEnclosure.IsBuildableTile(tile));
                bool needsWallBypass = siteInShared && wall && !site.TowerAccess &&
                    (wallTerrainUnbuildable || (site.Tries >= 4 && site.Tries % 2 == 0));
                bool nativeWallEnemyBlocked = frontierName != null && needsWallBypass &&
                    ClearanceHasEnemy(site.X, site.Y, site.Mapper, 0, 0, false, false, false, clearanceFoes);
                // Offline plan bypass for an unbuildable or 4x-failed plain Ring wall does NOT issue a native build call.
                // Run it before widened Clearance hysteresis (R_clear / VerifyClear) and the 31-tile ProblemBand so a
                // physically unbuildable tile (e.g. Bow Ridge 436,388) cannot deadlock at Tries==4 when no enemy is inside R=15.
                if(needsWallBypass && !observedRepair && !nativeWallEnemyBlocked &&
                    (!curtainDeferred || site.Tries >= 4) &&
                    !RepairWallWouldTrapInterior(site, buildings, sharedUnderway, ringLookup, ringGatesLookup) &&
                    !CurtainWallBlockedByUnbuiltGate(site, buildings, observedRepair, clearanceFoes, sharedUnderway, sharedGates) &&
                    !CurtainWallBlockedByUnbuiltTower(site, buildings, observedRepair, activeReservedTowers)) {
                    if(IsBypassTileCooling(tick, site.X, site.Y)) {
                        int coolUntil = BypassTileCooldownExpiry(site.X, site.Y);
                        if(site.Next < coolUntil) site.Next = coolUntil;
                        if(site.Tries >= 4 || onStandingFarm || wallTerrainUnbuildable) continue;
                    } else if(tick < nextBypass || !CanInvokeBypassThisTick(tick)) {
                        if(site.Tries >= 4) {
                            site.Next = Math.Max(nextBypass, tick + 10);
                            continue;
                        }
                    } else {
                        if(BypassCurtain(tick, site.X, site.Y, buildings)) {
                            Log(tick, "Linking the wall around blocked tile " + site.X + "," + site.Y + ".");
                            RefreshCurtain();
                            nextBypass = tick + 180;
                            return false;
                        }
                        Log(tick, "Wall bypass unavailable around blocked tile " + site.X + "," + site.Y +
                            " (tries " + site.Tries + ", struct " + tile.structure_layer + ", path " + tile.path_connection_layer + ").");
                        nextBypass = tick + 180;
                        if(site.Tries >= 4) site.Tries++;
                        site.Next = tick + (site.Tries >= 6 ? 3600 : 1200);
                        if(site.Tries >= 4 || onStandingFarm) continue;
                    }
                }
                // Contested-Zone Clearance FSM (b1cba4cf calibrated Euclidean distance; headless-safe):
                // pause normal builds through R_clear / VerifyClear(300t), and pause active breach repairs while
                // enemies remain inside R_native_block_cal (registering the sector for clearance sortie dispatch).
                if(frontierName!=null && IsBuildSiteContestedByClearance(tick,site.X,site.Y,site.Mapper,0,clearanceFoes,observedRepair)) {
                    site.Next=0;
                    enemyPausedBreach=true;
                    if(tick>=nextBreachPauseLog) {
                        Log(tick,"Contested-zone clearance paused build at "+site.X+","+site.Y+" (mapper "+site.Mapper+") while enemies remain inside R_clear / VerifyClear.");
                        nextBreachPauseLog=tick+600;
                    }
                    continue;
                }
                if(observedRepair && BreachRepairBlockedByEnemies(site)) {
                    site.Next=0;
                    enemyPausedBreach=true;
                    if(tick>=nextBreachPauseLog) {
                        Log(tick,"Castle breach repair paused at "+site.X+","+site.Y+" while enemies are inside build-block proximity.");
                        nextBreachPauseLog=tick+600;
                    }
                    continue;
                }
                if(observedRepair && BreachRepairBlockedByFriendlyUnit(site)) {
                    site.Next=0;
                    enemyPausedBreach=true;
                    continue;
                }
                if(frontierName!=null && !peaceActive && site.Tries>=2 &&
                    site.LastAttempt>=0 && !site.LastAttemptInPeace &&
                    site.LastProblemReportAttempt!=site.LastAttempt &&
                    tick-site.LastAttempt<=600 &&
                    HasEnemyNearBuildProblemBand(site.X,site.Y,site.Mapper,clearanceFoes)) {
                    site.LastProblemReportAttempt=site.LastAttempt;
                    ReportBuildSiteProblemBuild(tick,site.X,site.Y,site.Mapper,0);
                    site.Next=0;
                    enemyPausedBreach=true;
                    continue;
                }
                if(wall && !site.TowerAccess && RepairWallWouldTrapInterior(site,buildings,sharedUnderway,ringLookup,ringGatesLookup))continue;
                if(!FrontierAccessReady(site,own))continue;
                if(CurtainWallBlockedByUnbuiltGate(site,buildings,observedRepair,clearanceFoes,sharedUnderway,sharedGates))continue;
                if(CurtainWallBlockedByUnbuiltTower(site,buildings,observedRepair,activeReservedTowers))continue;
                if(!observedRepair && curtainDeferred && (wall && !site.TowerAccess || IsStoneGateMapper(mapper)))continue;
                // Once a priority climbable tower stands while saving stone to seal the curtain,
                // do not drain stone below the seal threshold on additional unstarted towers.
                if(!observedRepair && curtainDeferred && hasClimbableTower && CastleTowerMapper(mapper))continue;
                if(CurtainAccessBlocksInnerOutlet(site)) { site.Next=tick+600; continue; }
                // Route outer wall tiles around an existing inner-tier gatehouse outlet; if no detour exists
                // outside BlocksGateOutlet (e.g. Crater Lake cliff/lake right past the inner gate) and the tile
                // leaves the immediate inner doorway throat clear (!BlocksImmediateGateDoorway), fall through
                // and build the tile so Ring 2 seals instead of stalling forever at Tries == 0.
                if(siteInShared && wall && !site.TowerAccess && previousPerimeters.Count>0 &&
                    previousPerimeters.Any(p=>p.BlocksGateOutlet(site.X,site.Y,false))) {
                    bool immediateDoorway=previousPerimeters.Any(p=>p.BlocksImmediateGateDoorway(site.X,site.Y,false));
                    bool followerSeat=wallPlanPath!=null && shared.Keeps.Count>=2 && seat!=shared.Keeps.Min(k=>k.Owner);
                    int maxBypassTries=followerSeat ? 2 : 1;
                    if(immediateDoorway || site.OutletBypassAttempts<maxBypassTries) {
                        if(IsBypassTileCooling(tick,site.X,site.Y)) {
                            site.Next=Math.Max(site.Next,BypassTileCooldownExpiry(site.X,site.Y));
                            continue;
                        }
                        if(tick>=nextBypass && CanInvokeBypassThisTick(tick)) {
                            site.OutletBypassAttempts++;
                            bool bypassed=BypassCurtain(tick,site.X,site.Y,buildings);
                            nextBypass=tick+180;
                            if(bypassed) {
                                RefreshCurtain();
                                nextCurtainBuild=tick+10;
                                return false;
                            }
                            if(!immediateDoorway && site.OutletBypassAttempts>=maxBypassTries) {
                                Log(tick,"Inner-gate outlet bypass unavailable at "+site.X+","+site.Y+" (outside immediate doorway); building Ring "+ringStage+" wall to seal.");
                            } else {
                                site.Next=tick+180;
                                continue;
                            }
                        } else {
                            site.Next=Math.Max(nextBypass,tick+10);
                            continue;
                        }
                    }
                }
                // Each teammate enforces its own surveyed worker routes, even on
                // a revised shared plan published by another lord.
                if(shared!=null && wall && FrontierResourceReserved(site.X,site.Y)) {
                    if(!site.TowerAccess && tick>=nextBypass && !IsBypassTileCooling(tick,site.X,site.Y) && CanInvokeBypassThisTick(tick)) {
                        if(BypassCurtain(tick,site.X,site.Y,buildings))RefreshCurtain();
                        nextBypass=tick+600;
                    }
                    site.Next=tick+600;
                    continue;
                }
                if(CurtainSiteBlockedByResourceRoad(site))continue;
                // Repeatedly blocked Ring 1 non-divider gate (e.g. ally-estate/Clearance/terrain refusal):
                // shift cleanly along the perimeter instead of deadlocking Ring 1 seal.
                if(siteInShared && IsStoneGateMapper(mapper) && !site.DividerSite && shared.PlanStage<=1 &&
                    !observedRepair && site.Tries>=3) {
                    int shiftedX,shiftedY;
                    if(shared.TryShiftBlockedGate(site.X,site.Y,mapper,buildings,read,
                        (cx,cy)=>(cx==site.X && cy==site.Y) || ClearanceHasEnemy(cx,cy,mapper,0,0,false,false,false,clearanceFoes),
                        out shiftedX,out shiftedY)) {
                        RefreshCurtain();
                        if(wallPlanPath!=null && seat==shared.Keeps.Min(k=>k.Owner))PublishFrontierWall();
                        Log(tick,"Shifted repeatedly blocked Ring 1 gate from "+site.X+","+site.Y+" to "+shiftedX+","+shiftedY+".");
                        nextCurtainBuild=tick+10;
                        return false;
                    }
                }
                if(needsWallBypass) {
                    if(IsBypassTileCooling(tick,site.X,site.Y)) {
                        int coolUntil=BypassTileCooldownExpiry(site.X,site.Y);
                        if(site.Next<coolUntil)site.Next=coolUntil;
                        if(site.Tries>=4 || onStandingFarm || wallTerrainUnbuildable)continue;
                    } else if(tick<nextBypass || !CanInvokeBypassThisTick(tick)) {
                        if(site.Tries>=4) {
                            site.Next=Math.Max(nextBypass,tick+10);
                            continue;
                        }
                    } else {
                        if(BypassCurtain(tick,site.X,site.Y,buildings)) {
                            Log(tick,"Linking the wall around blocked tile "+site.X+","+site.Y+".");
                            RefreshCurtain();
                            nextBypass=tick+180;
                            return false;
                        }
                        Log(tick,"Wall bypass unavailable around blocked tile "+site.X+","+site.Y+
                            " (tries "+site.Tries+", struct "+tile.structure_layer+", path "+tile.path_connection_layer+").");
                        nextBypass=tick+180;
                        if(site.Tries>=4)site.Tries++;
                        site.Next=tick+(site.Tries>=6 ? 3600 : 1200);
                        if(site.Tries>=4 || onStandingFarm)continue;
                    }
                }
                if (tile.path_connection_layer<=0 || tile.structure_layer!=0 || onStandingFarm || StandingWall(tile) || (shared==null && site.Tries>=6)) continue;
                int cost=CurtainSiteStoneCost(mapper);
                // Preserve the first barracks allocation from all new masonry.
                // Previously observed curtain/gate repairs retain emergency priority.
                bool actualRepair=observedRepair;
                int reserve=frontierName!=null && !actualRepair?CastleServicePolicy.StoneReserve(own.Any(b=>b.Type==StoneBarracks)):0;
                if(frontierName!=null && (CastleTowerMapper(mapper) || mapper==StairMapper || site.TowerAccess) && !LayerDefenseSiteFunded(site,hud,own))continue;
                if(hud->resources[GoodStone]<cost+reserve) {
                    if(frontierName==null && hud->gold>(threatCount>=8?220:140) && tick%180==0) {
                        playerOrders.Buy(Enums.Goods.STORED_STONE_BLOCKS);
                        nextCurtainBuild=tick+60;
                        return true;
                    }
                    continue;
                }
                // If closing a plain curtain wall across an unbuildable tower's footprint, demote that
                // tower now so any missing boundary outline cursor tile (e.g. East/South SquareTower 113)
                // is restored as a plain wall tile and the perimeter seals cleanly.
                if(wall && !site.TowerAccess && !observedRepair && shared!=null && curtain!=null) {
                    Site overlapped=curtain.FirstOrDefault(t=>CastleTowerMapper(t.Mapper) && !t.Confirmed &&
                        !activeReservedTowers.Contains(t) && !IsTowerStanding(t,buildings) &&
                        InTowerFootprint(site.X,site.Y,t.X,t.Y,t.Mapper));
                    if(overlapped!=null) DemoteUnbuildableTowerToCurtainWall(tick,overlapped,buildings,read);
                }
                LogEstateOrder(tick,hud,observedRepair ? "breach repair" : immediateOnly ? "close-threat fortification" : "curtain fortification",
                    mapper,site.X,site.Y,"assigned site at keep distance "+SupportDistance(site.X,site.Y,home.X,home.Y));
                if(wall || crenel || mapper==StairMapper) {
                    playerOrders.BeginMapTool((Enums.eMappers)mapper);
                    drawing=site; drawPhase=0; MouseX=site.X; MouseY=site.Y;
                } else playerOrders.PlaceMapTool((Enums.eMappers)mapper,site.X,site.Y);
                if(observedRepair)
                    Log(tick,"Castle breach repair: "+(IsStoneGateMapper(mapper) ? "replacing destroyed gatehouse" : "re-sealing breached wall")+" at "+site.X+","+site.Y+".");
                site.Tries++;
                site.LastAttempt=tick;
                site.LastAttemptInPeace=peaceActive;
                site.Next=tick+(observedRepair ? (site.Tries<3 ? 240 : 1200) :
                    mapper==StairMapper && site.Tries>=3 ? 60 :
                    wall && !site.TowerAccess && shared!=null && site.Tries>=4 && site.Tries%2==0 ? 120 :
                    wall && !site.TowerAccess && shared!=null && site.Tries==3 ? 360 :
                    shared!=null && site.Tries>=3 ? 1800 : 360);
                if(ring3PlainWallCount>Ring3MaxSitesScannedPerTick && ring3PlainWallsEvaluated>0)
                    ring3ScanCursor=(ring3ScanCursor+ring3PlainWallsEvaluated) % ring3PlainWallCount;
                int cadence=PeacePhasePolicy.CurtainBuildCadenceTicks(observedRepair,frontierName!=null,enclosed,CurrentPeacePhase(hud));
                nextCurtainBuild=tick+cadence;
                return true;
            }
        }
        if(ring3PlainWallCount>Ring3MaxSitesScannedPerTick && ring3PlainWallsEvaluated>0)
            ring3ScanCursor=(ring3ScanCursor+ring3PlainWallsEvaluated) % ring3PlainWallCount;
        // Final-gap outline/contour tower check: if an unbuildable tower sits directly on the Ring 1
        // boundary outline OR covers a Ring 2/3 min-cut contour gap without plain walls, demote it
        // and restore all missing contour wall tiles so LayerSealed never stalls on a physical hole.
        if(!enclosed && shared!=null && curtain!=null && !curtainDeferred && !sharedUnionThrottled && !ring2Throttled && !ring3Throttled) {
            Site outlineGapTower=curtain.FirstOrDefault(t=>CastleTowerMapper(t.Mapper) && !t.Confirmed &&
                !activeReservedTowers.Contains(t) && !IsTowerStanding(t,buildings) &&
                ((shared.IsOnBoundaryOutline(t.X,t.Y) &&
                    !curtain.Any(w=>w.Mapper==WallMapper && !w.TowerAccess && w.X==t.X && w.Y==t.Y) &&
                    !TeamEnclosure.NaturalBarrier(read(t.X,t.Y)) && !StandingWall(read(t.X,t.Y))) ||
                 shared.TowerCoversContourGap(t.X,t.Y,t.Mapper,buildings,read)) &&
                !IsPeaceOutpostBlockedSite(new Site{X=t.X,Y=t.Y,Mapper=WallMapper},clearanceFoes) &&
                !IsTowerContestedByClearanceReadOnly(new Site{X=t.X,Y=t.Y,Mapper=WallMapper},clearanceFoes));
            if(outlineGapTower!=null && DemoteUnbuildableTowerToCurtainWall(tick,outlineGapTower,buildings,read)) {
                nextCurtainBuild=tick+10;
                return false;
            }
        }
        // Final-gap redundant failed gate demotion: if an outer ring has a permanently failed/rubble
        // non-divider gate while another gate stands, replace its aperture with plain walls so Ring 2/3 seals.
        if(!enclosed && shared!=null && curtain!=null && !curtainDeferred && !initialBreach && !sharedUnionThrottled && !ring2Throttled && !ring3Throttled && previousPerimeters.Count>0) {
            bool allowDefensiveClosedPost=sharedUnderway;
            var redundantGate=shared.Sites.FirstOrDefault(g=>IsStoneGateMapper(g.Mapper) && !g.DividerSite &&
                IsRedundantFailedGate(shared,g,buildings,read,allowDefensiveClosedPost) &&
                !IsPeaceOutpostBlockedSite(new Site{X=g.X,Y=g.Y,Mapper=WallMapper},clearanceFoes) &&
                !IsTowerContestedByClearanceReadOnly(new Site{X=g.X,Y=g.Y,Mapper=WallMapper},clearanceFoes));
            if(redundantGate!=null && DemoteRedundantFailedGateToCurtainWall(tick,redundantGate,buildings,read)) {
                nextCurtainBuild=tick+10;
                return false;
            }
        }
        FinalizePerimeterEnclosure(tick,buildings,hud);
        // Once Ring 2 is sealed (tier == 2) with no observed breach or remaining Ring 2 sealing work,
        // give enemy-facing Ring 2 CRENAL=26 battlements their priority window ahead of Ring 3.
        if(shared!=null && Math.Max(ringStage,shared.PlanStage)==2 && enclosed && !initialBreach && !immediateOnly &&
            TryPlaceSealedRing2PriorityCrenel(tick,hud,own,buildings,clearanceFoes,read))
            return true;
        int pollCadence=enemyPausedBreach ? 10 : PeacePhasePolicy.CurtainBuildCadenceTicks(false,frontierName!=null,enclosed,CurrentPeacePhase(hud));
        nextCurtainBuild=tick+pollCadence;
        return false;
    }
}
