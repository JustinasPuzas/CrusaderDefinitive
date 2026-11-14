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
        sharedDistance=rules.Number("shared_distance",64,20,96);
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
        if(councilFile==null || tick%250!=0 || frontierBuilders.Length<2) return;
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
            case 1:return 4*growthStage;
            case 20:return (specialty==FrontierLords.Specialty.Siege ? 3 : 2)*growthStage;
            case 3:case 4:case 5:case 30:return 2*growthStage;
            case 12:case 15:case 34:return growthStage;
            case 17:case 32:return (specialty==FrontierLords.Specialty.Food?5:3)*growthStage;
            default:return 0;
        }
    }

    // Survey while the approaches are still empty. Protect the chosen route from
    // our own building placements until the treasury can fund the first curtain.
    private void ReserveOuter(int tick,List<Building> buildings)
    {
        if(frontierName==null || shared!=null || reservedOuter!=null || tick<nextOuterReserve || tick>10000) return;
        nextOuterReserve=tick+2000;
        var allies=buildings.Where(k=>k.Type>=40 && k.Type<=44 && frontierBuilders.Contains(k.Owner));
        var cluster=TeamEnclosure.Cluster(home,allies,sharedDistance);
        if(cluster.Count!=1) return;
        for(int margin=outerMargin; margin>=18 && reservedOuter==null; margin-=4)
            reservedOuter=TeamEnclosure.Outer(cluster,enemy,buildings,Terrain,null,margin);
    }

    private void GrowFrontier(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings)
    {
        if(frontierName==null || tick<nextGrowthSurvey || tick<12000 || drawing!=null) return;
        nextGrowthSurvey=tick+(frontierMilestone=="outer_wall" ? 450 : 1200);
        if(!peaceActive && threatCount>=8 || own.Count<14 || hud->total_food<10 || hud->gold<110) return;
        // A productive settlement can expand repeatedly during long peace. A crowded
        // keep or an adviser request can bring the next stage forward.
        int local=own.Count(b=>Math.Max(Math.Abs(b.X-home.X),Math.Abs(b.Y-home.Y))<=20);
        int stage=Math.Min(5,1+(tick-12000)/20000);
        if(growthStage<stage && (local>=14 || own.Count>=22 || frontierMilestone=="economy" || frontierMilestone=="outer_wall")) {
            growthStage++;
            Log(tick,frontierName+" expanding economy to stage "+growthStage);
        }
        if(growthStage<=ringStage || ringStage>=3 || (shared!=null && !enclosed && ringStage>0)) return;
        if(hud->resources[4]<8 && hud->gold<320) return;
        var allied=AlliedKeeps(buildings,hud).Where(k=>frontierBuilders.Contains(k.Owner)).ToList();
        var cluster=TeamEnclosure.Cluster(home,allied,sharedDistance);
        var enemyKeep=buildings.Where(b=>b.Type>=40 && b.Type<=44 && Opposes(b.Owner))
            .OrderBy(b=>cluster.Min(k=>Math.Max(Math.Abs(k.X-b.X),Math.Abs(k.Y-b.Y)))).ThenBy(b=>b.Owner).FirstOrDefault();
        var ring=cluster.Count==1 && shared==null && reservedOuter!=null ? reservedOuter :
            FrontierWallPlan(cluster,enemyKeep,buildings,shared,outerMargin+8*ringStage,ringStage+1);
        if(ring==null) return;
        if(shared!=null) previousPerimeters.Add(shared);
        shared=ring; reservedOuter=null; ringStage++; enclosed=false;
        curtain=CurtainWork().Select(LocalSite).ToList();
        Log(tick,frontierName+" planning outer wall "+ringStage+" around seats "+String.Join(",",cluster.Select(k=>k.Owner))
            +" using "+ring.NaturalTiles+" impassable tiles and "+ring.ExistingWallTiles+" standing defenses.");
    }
}
