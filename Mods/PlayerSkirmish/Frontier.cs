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
        return frontierName!=null && hud!=null && !IsPeaceEcoBoom(hud) && shared!=null &&
            ringStage>=1 && ringStage<3 && hud->resources[GoodStone]>=40 &&
            hud->total_food>=20 && hud->gold>=110;
    }

    private void GrowFrontier(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings)
    {
        if(frontierName==null || tick<nextGrowthSurvey || tick<12000 || drawing!=null) return;
        bool ringSurveyFast=frontierMilestone=="outer_wall" || IsFortifyFocus(focus) ||
            (ringStage==2 && shared!=null && hud->resources[GoodStone]>=40);
        nextGrowthSurvey=tick+(ringSurveyFast ? 450 : 1200);
        if(!peaceActive && threatCount>=8 || own.Count<14 || hud->total_food<10 || hud->gold<110) return;
        // A productive settlement can expand repeatedly during long peace. A crowded
        // keep or an adviser request can bring the next stage forward.
        int local=own.Count(b=>Math.Max(Math.Abs(b.X-home.X),Math.Abs(b.Y-home.Y))<=20);
        int stage=Math.Min(5,1+(tick-12000)/20000);
        if(FrontierGrowthReady(hud) && growthStage<stage && (local>=14 || own.Count>=22 || frontierMilestone=="economy" || frontierMilestone=="outer_wall" ||
            IsBoomPosture(posture) || IsEconomyFocus(focus) || IsFortifyFocus(focus))) {
            growthStage++;
            Log(tick,frontierName+" expanding economy to stage "+growthStage);
        }
        if(IsPeaceEcoBoom(hud))return;
        string layerReason=null;
        if(shared==null || !InnerLayerReady(buildings,out layerReason)) {LayerStatus(tick,shared==null?"keep enclosure not planned":layerReason);return;}
        if(ringStage>=3) return;
        var read=layerTerrain ?? Terrain;
        if(ringStage==2) {
            if(!shared.IsClosed(buildings,read) || !shared.LayerFunctional(buildings,read,closedWorkerGates.Keys,out layerReason))return;
            if(hud->resources[GoodStone]>=40 || hud->gold>=800) {
                var alliedR3=AlliedKeeps(buildings,hud).Where(k=>frontierBuilders.Contains(k.Owner)).ToList();
                var clusterR3=TeamEnclosure.Cluster(home,alliedR3,sharedDistance);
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
        if(!shared.IsClosed(buildings,read))return;
        if(hud->resources[GoodStone]<8 && hud->gold<320) return;
        var allied=AlliedKeeps(buildings,hud).Where(k=>frontierBuilders.Contains(k.Owner)).ToList();
        var cluster=TeamEnclosure.Cluster(home,allied,sharedDistance);
        var enemyKeep=buildings.Where(b=>IsKeep(b.Type) && Opposes(b.Owner))
            .OrderBy(b=>cluster.Min(k=>Math.Max(Math.Abs(k.X-b.X),Math.Abs(k.Y-b.Y)))).ThenBy(b=>b.Owner).FirstOrDefault();
        var ring=cluster.Count==1 && shared==null && reservedOuter!=null ? ReservedWorkerRing(buildings) :
            FrontierWallPlan(cluster,enemyKeep,buildings,shared,outerMargin+8*ringStage,ringStage+1);
        if(ring==null) return;
        if(shared!=null) previousPerimeters.Add(shared);
        else if(firstCurtain==null)firstCurtain=curtain;
        shared=ring; reservedOuter=null; ringStage++; enclosed=false;
        curtain=CurtainWork().Select(LocalSite).ToList();
        nextStoneReview=0;
        Log(tick,frontierName+" planning outer wall "+ringStage+" around seats "+String.Join(",",cluster.Select(k=>k.Owner))
            +" using "+ring.NaturalTiles+" impassable tiles and "+ring.ExistingWallTiles+" standing defenses.");
    }
}
