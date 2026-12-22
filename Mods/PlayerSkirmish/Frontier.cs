using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crusader.Game;
using E=EngineInterface;

public sealed unsafe partial class Captain
{
    private string frontierName, frontierAdviser="local", frontierMilestone="automatic";
    private FrontierLords.Specialty specialty;
    private bool frontierLeader;
    private int frontierTeam, leaderSeat, growthStage, nextGrowthSurvey, ringStage, sharedDistance, outerMargin;
    private int followerUnionWaitSince;
    private const int FollowerUnionGraceTicks = 600;
    private int[] frontierBuilders;
    private int frontierTarget, nextOuterReserve=500;
    private TeamEnclosure reservedOuter;
    private List<Site> firstCurtain;
    private string councilFile, lastDirective;
    private readonly List<TeamEnclosure> previousPerimeters=new List<TeamEnclosure>();

    internal void SetFrontier(string name,int[] party,int team)
    {
        if(!FrontierLords.Names.Contains(name)) throw new ArgumentException("Unknown Frontier lord.");
        frontierName=name; specialty=FrontierLords.Role(name); frontierTeam=team;
        frontierBuilders=party.Distinct().OrderBy(s=>s).ToArray();
        var rules=new FrontierLords.Rules(Environment.GetEnvironmentVariable("FRONTIER_TEAM_RULES") ?? FrontierLords.ReadRules());
        leaderSeat=rules.Leader(team,frontierBuilders);
        frontierLeader=seat==leaderSeat;
        frontierAdviser=frontierLeader ? rules.Adviser(team,leaderSeat) : "local";
        sharedDistance=rules.Number("shared_distance",TeamEnclosure.AlliedUnionMaxKeepDistance,20,96);
        outerMargin=rules.Number("outer_margin",30,18,48);
        Guid session;
        if(Guid.TryParse(Environment.GetEnvironmentVariable("FRONTIER_SESSION"),out session)) {
            string dir=Path.Combine(adviserRoot,"parties");
            Directory.CreateDirectory(dir);
            councilFile=Path.Combine(dir,session.ToString("N")+"-"+leaderSeat+".txt");
        }
        Log(0,name+" on seat "+seat+", team "+team+", leader seat "+leaderSeat+", adviser "+frontierAdviser);
    }

    private void ShareFrontierPlan(int tick)
    {
        // In the regression peer, read after a frame barrier so process
        // scheduling cannot decide whether a follower sees the new plan.
        int readOffset=0;
#if HEADLESS_LOCKSTEP
        if(!frontierLeader) readOffset=50;
#endif
        if(councilFile==null || tick%250!=readOffset || frontierBuilders.Length<2) return;
        try {
            if(frontierLeader) {
                frontierTarget=enemy==null ? 0 : enemy.Owner;
                string directive=posture+"|"+focus+"|"+frontierMilestone+"|"+frontierTarget;
                if(directive!=lastDirective) {Publish(councilFile,directive);lastDirective=directive;}
            } else if(File.Exists(councilFile)) {
                string directive=File.ReadAllText(councilFile);
                string[] parts=directive.Split('|');
                int target;
                if(parts.Length==4 && int.TryParse(parts[3],out target) && Opposes(target) &&
                    ApplyFrontierAdvice(parts[0],parts[1],parts[2])) frontierTarget=target;
            }
        } catch(IOException) { } // Re-read the team's last complete order on the next council tick.
    }

    private int ExtraCapacity(Plan plan)
    {
        if(growthStage==0) return 0;
        switch(plan.Type) {
            case Hovel:return 4*growthStage;
            case Quarry:return (specialty==FrontierLords.Specialty.Siege ? 3 : 2)*growthStage;
            case Woodcutter:case OxTether:case IronMine:case WheatFarm:return 2*growthStage;
            case Fletcher:case Armourer:case Mill:return growthStage;
            case Bakery:case Orchard:return (specialty==FrontierLords.Specialty.Food?5:3)*growthStage;
            default:return 0;
        }
    }

    // Survey while the approaches are still empty. Protect the chosen route from
    // our own building placements until the treasury can fund the first curtain.
    private void ReserveOuter(int tick,List<Building> buildings)
    {
        if(frontierName==null || shared!=null || reservedOuter!=null || tick<nextOuterReserve || tick>10000) return;
        nextOuterReserve=tick+2000;
        var allies=buildings.Where(k=>IsKeep(k.Type) && frontierBuilders.Contains(k.Owner));
        var cluster=TeamEnclosure.Cluster(home,allies,sharedDistance);
        if(cluster.Count!=1) return;
        for(int margin=outerMargin; margin>=18 && reservedOuter==null; margin-=4)
            reservedOuter=TeamEnclosure.Layered(cluster,enemy,buildings,Terrain,null,1);
    }

    // Use the surveyed building line while the truce still leaves time to finish it.
    // Ordinary expansion has a much larger gold threshold to protect the wartime treasury.
    private void StartPeaceCurtain(int tick,E.PlayStateReturnData* hud,List<Building> buildings)
    {
        if(IsPeaceEcoBoom(hud))return;
        if(!peaceActive || peaceMinutes<10 || reservedOuter==null || shared!=null || drawing!=null ||
            tick<peaceMinutes*800 || hud->resources[GoodStone]<35 || hud->total_food<45 || hud->gold<1600 ||
            Count(counts,Market)==0 || Count(counts,Granary)==0)return;
        firstCurtain=curtain;
        shared=ReservedWorkerRing(buildings);reservedOuter=null;ringStage=1;enclosed=false;
        curtain=CurtainWork().Select(LocalSite).ToList();
        Log(tick,"Building the surveyed peacetime perimeter with "+curtain.Count(s=>s.Mapper==LookoutTowerMapper && !s.KeepPost)+
            " outer lookouts, "+curtain.Count(s=>s.Mapper==SquareTowerMapper)+" artillery tower sites and "+
            curtain.Count(s=>IsStoneGateMapper(s.Mapper))+" gate sites.");
    }

    private TeamEnclosure ReservedWorkerRing(List<Building> buildings)
    {
        var updated=reservedOuter.WithWorkerGates(enemy,buildings,Terrain);
        return ConflictsWithResourceRoad(updated) ? reservedOuter : updated;
    }

    private bool CanSurveyOuterRingGrowth(E.PlayStateReturnData* hud)
    {
        if(frontierName==null || hud==null || IsPeaceEcoBoom(hud) || shared==null ||
            ringStage<1 || ringStage>=3 || hud->total_food<20 || hud->gold<110)return false;
        if(ringStage==1 && !(alliedLords!=null && alliedLords.Count>0) && IsRing2AdoptionThrottled(hud,false))
            return false;
        if(hud->resources[GoodStone]>=40)return true;
        // Close allied pairs on Ring 1 (e.g. MP-Two Falls) can survey Shared Allied Union Ring 2
        // once Ring 1 seals (or after peace ends) using the 8-stone / 320-gold Ring 2 threshold.
        return ringStage==1 && alliedLords!=null && alliedLords.Count>0 &&
            (enclosed || !peaceActive) &&
            (hud->resources[GoodStone]>=8 || hud->gold>=320);
    }

    private bool CloseAlliedUnionStage2Ready(List<Building> cluster,List<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
    {
        if(ringStage!=1 || shared==null || cluster==null || cluster.Count<2 || seat!=cluster.Min(k=>k.Owner))return false;
        int keepDist,gap;
        if(!TeamEnclosure.CanFormAlliedUnion(cluster,null,out keepDist,out gap))return false;
        if(shared.IsClosed(buildings,read))return true;
        // For close allied clusters (<= 72 tiles, e.g. MP-Two Falls dist=44.6), allow the architect to
        // plan & publish Shared Allied Union Ring 2 once peace ends OR once all clustered allies have
        // Ring 1 towers standing, without waiting indefinitely on ally-facing/Clearance-blocked solo Ring 1.
        if(!peaceActive)return true;
        return cluster.All(k=>buildings.Any(b=>b.Owner==k.Owner && TeamEnclosure.Tower(b.Type) &&
            SupportDistance(b.X,b.Y,k.X,k.Y)<=32));
    }

    private bool FollowerAlliedUnionStage2Ready(int tick,List<Building> cluster,List<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
    {
        if(ringStage!=1 || shared==null || cluster==null || cluster.Count<2 || seat==cluster.Min(k=>k.Owner)) {
            followerUnionWaitSince=0;
            return false;
        }
        int keepDist,gap;
        if(!TeamEnclosure.CanFormAlliedUnion(cluster,null,out keepDist,out gap))return false;
        if(!shared.IsClosed(buildings,read))return false;
        string path=FrontierWallPath(cluster);
        if(path!=null) {
            try {
                int existingStage; string revision,uGroup,dTag; TeamEnclosure existingPlan;
                if(ReadFrontierWall(path,cluster,out existingStage,out revision,out uGroup,out dTag,out existingPlan) && existingStage>=2)
                    return true;
            } catch(IOException) { }
            catch(FormatException) { }
        }
        int archSeat=cluster.Min(k=>k.Owner);
        var archKeep=cluster.FirstOrDefault(k=>k.Owner==archSeat);
        bool archHasTower=archKeep!=null && buildings.Any(b=>b.Owner==archSeat && TeamEnclosure.Tower(b.Type) &&
            SupportDistance(b.X,b.Y,archKeep.X,archKeep.Y)<=32);
        // If peace has ended or the architect is behind (no Ring 1 towers), let the follower who sealed
        // Ring 1 first publish Shared Allied Union Ring 2 immediately; otherwise allow a short architect grace window.
        if(!peaceActive || !archHasTower)return true;
        if(followerUnionWaitSince==0) followerUnionWaitSince=tick;
        return tick-followerUnionWaitSince>=FollowerUnionGraceTicks;
    }

    private void GrowFrontier(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings)
    {
        if(frontierName==null || tick<nextGrowthSurvey || (tick<12000 && peaceActive) || drawing!=null) return;
        bool ringSurveyFast=frontierMilestone=="outer_wall" || IsFortifyFocus(focus) ||
            (ringStage==2 && shared!=null && hud->resources[GoodStone]>=40) ||
            (ringStage==1 && alliedLords!=null && alliedLords.Count>0 && shared!=null && enclosed);
        nextGrowthSurvey=tick+(ringSurveyFast ? 450 : 1200);
        if(hud->total_food<10 || hud->gold<110) return;
        int effectiveSharedDist=sharedDistance>0 ? sharedDistance : TeamEnclosure.AlliedUnionMaxKeepDistance;
        var alliedForUnion=AlliedKeeps(buildings,hud).Where(k=>frontierBuilders.Contains(k.Owner)).ToList();
        var unionCluster=TeamEnclosure.Cluster(home,alliedForUnion,effectiveSharedDist);
        var read=layerTerrain ?? Terrain;
        bool closeUnionReady=CloseAlliedUnionStage2Ready(unionCluster,buildings,read);
        bool followerUnionReady=!closeUnionReady && FollowerAlliedUnionStage2Ready(tick,unionCluster,buildings,read);
        bool unionStage2Ready=closeUnionReady || followerUnionReady;
        if(!unionStage2Ready && (!peaceActive && threatCount>=8 || own.Count<14)) return;
        // A productive settlement can expand repeatedly during long peace. A crowded
        // keep or an adviser request can bring the next stage forward.
        int local=own.Count(b=>Math.Max(Math.Abs(b.X-home.X),Math.Abs(b.Y-home.Y))<=20);
        int stage=Math.Min(5,1+Math.Max(0,tick-12000)/20000);
        if(tick>=12000 && own.Count>=14 && (!peaceActive ? threatCount<8 : true) &&
            FrontierGrowthReady(hud) && growthStage<stage && (local>=14 || own.Count>=22 || frontierMilestone=="economy" || frontierMilestone=="outer_wall" ||
            IsBoomPosture(posture) || IsEconomyFocus(focus) || IsFortifyFocus(focus))) {
            growthStage++;
            Log(tick,frontierName+" expanding economy to stage "+growthStage);
        }
        if(IsPeaceEcoBoom(hud))return;
        string layerReason=null;
        if(shared==null) {LayerStatus(tick,"keep enclosure not planned");return;}
        if(ringStage<2 && !unionStage2Ready && !InnerLayerReady(buildings,out layerReason)) {LayerStatus(tick,layerReason);return;}
        if(ringStage>=3) return;
        if(ringStage==2) {
            if(!shared.IsClosed(buildings,read) || !shared.LayerFunctional(buildings,read,closedWorkerGates.Keys,out layerReason)) {
                if(!String.IsNullOrEmpty(layerReason))LayerStatus(tick,layerReason);
                return;
            }
            if(hud->resources[GoodStone]>=40 || hud->gold>=800) {
                var alliedR3=AlliedKeeps(buildings,hud).Where(k=>frontierBuilders.Contains(k.Owner)).ToList();
                var clusterR3=TeamEnclosure.Cluster(home,alliedR3,effectiveSharedDist);
                var enemyR3=buildings.Where(b=>IsKeep(b.Type) && Opposes(b.Owner))
                    .OrderBy(b=>clusterR3.Min(k=>Math.Max(Math.Abs(k.X-b.X),Math.Abs(k.Y-b.Y)))).ThenBy(b=>b.Owner).FirstOrDefault();
                var ring3=FrontierWallPlan(clusterR3,enemyR3,buildings,shared,outerMargin+8*ringStage,3);
                if(ring3!=null) {
                    previousPerimeters.Add(shared);
                    shared=ring3; reservedOuter=null; ringStage=3; enclosed=false;
                    curtain=CurtainWork().Select(LocalSite).ToList();
                    LayerSlots(shared,buildings,3);
                    nextStoneReview=0;
                    Log(tick,frontierName+" planning Ring 3 natural-barrier enclosure around seats "+String.Join(",",clusterR3.Select(k=>k.Owner))
                        +" using "+ring3.NaturalTiles+" natural barriers and "+(ring3.Ring3Info!=null?ring3.Ring3Info.OverflowPads.Count:0)+" connected overflow pads.");
                    return;
                }
            }
            if(hud->resources[GoodStone]>=100 && hud->gold>=2000 &&
                LayerSlots(shared,buildings,2).Count(s=>read(s.X,s.Y).structure_layer==0)<2 && seat==shared.Keeps.Min(k=>k.Owner)) {
                var section=shared.ManufacturingSection(enemy,buildings,read);
                if(section!=null) {shared=section;curtain=CurtainWork().Select(LocalSite).ToList();LayerSlots(shared,buildings,2);enclosed=false;nextStoneReview=0;if(wallPlanPath!=null)PublishFrontierWall();LayerStatus(tick,"manufacturing section expanded; new contour completion pending");}
                else LayerStatus(tick,"no safe manufacturing section fits around minerals, roads and terrain");
            }
            return;
        }
        if(!unionStage2Ready && !shared.IsClosed(buildings,read))return;
        if(ringStage==1 && !unionStage2Ready && IsRing2AdoptionThrottled(hud,false))return;
        if(hud->resources[GoodStone]<8 && hud->gold<320) return;
        var enemyKeep=buildings.Where(b=>IsKeep(b.Type) && Opposes(b.Owner))
            .OrderBy(b=>unionCluster.Min(k=>Math.Max(Math.Abs(k.X-b.X),Math.Abs(k.Y-b.Y)))).ThenBy(b=>b.Owner).FirstOrDefault();
        var ring=unionCluster.Count==1 && shared==null && reservedOuter!=null ? ReservedWorkerRing(buildings) :
            FrontierWallPlan(unionCluster,enemyKeep,buildings,shared,outerMargin+8*ringStage,ringStage+1,closeUnionReady,followerUnionReady);
        if(ring==null) return;
        followerUnionWaitSince=0;
        if(shared!=null) previousPerimeters.Add(shared);
        else if(firstCurtain==null)firstCurtain=curtain;
        shared=ring; reservedOuter=null; ringStage++; enclosed=false;
        curtain=CurtainWork().Select(LocalSite).ToList();
        nextStoneReview=0;
        Log(tick,frontierName+" planning outer wall "+ringStage+" around seats "+String.Join(",",unionCluster.Select(k=>k.Owner))
            +" using "+ring.NaturalTiles+" impassable tiles and "+ring.ExistingWallTiles+" standing defenses.");
    }
}
