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
        public bool Confirmed,TowerAccess,KeepPost;
    }
    private List<Site> curtain;
    private List<Site> frontierEarlyPost;
    private int nextEarlyPostSurvey;
    private readonly HashSet<int> alliedLords;
    private TeamEnclosure shared;
    private int nextSharedSurvey=100,nextBypass,nextCurtainBuild;
    private HashSet<string> layerObservedOpenGates;
    private bool enclosed;
    private Site drawing;
    private int drawPhase;
    private int frontX, frontY;
    private string wallPlanPath, wallRevision;
    private int wallPlanStage;
    private readonly Dictionary<int,string> wallRequests=new Dictionary<int,string>();
    private static bool WallOrBuilding(E.LogicDebugInfo cell)
    { return cell.structure_layer!=0 || StandingWall(cell); }
    private static bool StandingWall(E.LogicDebugInfo cell)
    { return TeamEnclosure.Wall(cell); }

    private string FrontierWallPath(List<Building> group)
    {
        return councilFile==null ? null : councilFile+".walls-"+String.Join("-",group.OrderBy(k=>k.Owner).Select(k=>k.Owner));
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
        stage=0; revision=null; plan=null;
        if(path==null) return false;
        string value=null;
#if HEADLESS_LOCKSTEP
        // The architect can revise its own work more than once in a step.
        pendingWalls.TryGetValue(path,out value);
#endif
        if(value==null && !File.Exists(path)) return false;
        string[] parts=(value ?? File.ReadAllText(path)).Split('\n');
        Guid id;
        if(parts.Length!=3 || !int.TryParse(parts[0],out stage) || stage<0 || stage>3 || !Guid.TryParse(parts[1],out id))
            throw new InvalidDataException("Invalid Frontier enclosure publication.");
        revision=parts[1];
        plan=TeamEnclosure.Import(parts[2],group);
        return true;
    }

    private bool ConflictsWithResourceRoad(TeamEnclosure plan)
    {
        return plan!=null && resourcePerimeter!=null && plan.Sites.Any(site=>
            FrontierResourceReserved(site.X,site.Y) && !IsStoneGateMapper(site.Mapper));
    }

    private void PublishFrontierWall()
    {
        wallRevision=Guid.NewGuid().ToString("N");
        SendWallUpdate(wallPlanPath,wallPlanStage+"\n"+wallRevision+"\n"+shared.Export());
    }

    private TeamEnclosure PlanRingForStage(List<Building> group,Building opponent,List<Building> buildings,
        TeamEnclosure previous,int stage)
    {
        var read=layerTerrain ?? Terrain;
        int effectiveMapSize=mapMax>mapMin ? mapMax-mapMin : 800;
        if(stage>=3 && previous!=null) {
            return TeamEnclosure.PlanRing3(group,opponent,buildings,read,InnerLayer,previous,CastleScratch,effectiveMapSize);
        }
        if(stage==2 && previous!=null) {
            var r2=TeamEnclosure.PlanRing2(group,opponent,buildings,read,previous,CastleScratch,effectiveMapSize);
            if(r2!=null)return r2;
        }
        return TeamEnclosure.Layered(group,opponent,buildings,read,previous,previous==null?1:2);
    }

    private TeamEnclosure FrontierWallPlan(List<Building> group,Building opponent,List<Building> buildings,
        TeamEnclosure previous,int radius,int stage)
    {
        string path=FrontierWallPath(group);
        var read=layerTerrain ?? Terrain;
        if(path==null || group.Count==1) {
            if(previous!=null && !previous.IsClosed(buildings,read))return null;
            var candidate=PlanRingForStage(group,opponent,buildings,previous,stage);
            return ConflictsWithResourceRoad(candidate) ? null : candidate;
        }
        try {
            int existingStage; string revision; TeamEnclosure plan;
            bool published=ReadFrontierWall(path,group,out existingStage,out revision,out plan);
            if(published && existingStage>=stage) {
                if(existingStage!=stage) return null;
                wallPlanPath=path; wallPlanStage=stage; wallRevision=revision;
                return plan;
            }
            if(seat!=group.Min(k=>k.Owner) || published && existingStage+1!=stage ||
                previous!=null && !previous.IsClosed(buildings,read)) return null;
            plan=PlanRingForStage(group,opponent,buildings,previous,stage);
            if(plan==null || ConflictsWithResourceRoad(plan)) return null;
            string nextRevision=Guid.NewGuid().ToString("N");
            SendWallUpdate(path,stage+"\n"+nextRevision+"\n"+plan.Export());
            wallPlanPath=path; wallPlanStage=stage; wallRevision=nextRevision;
            return plan;
        } catch(IOException) {return null;}
        catch(FormatException) {return null;}
    }

    private void SyncFrontierWalls(int tick,List<Building> buildings)
    {
        if(frontierName==null || councilFile==null || tick%60!=0 || drawing!=null) return;
        var keeps=buildings.Where(k=>IsKeep(k.Type) && frontierBuilders.Contains(k.Owner));
        var group=TeamEnclosure.Cluster(home,keeps,sharedDistance);
        if(group.Count<2) return;
        string path=FrontierWallPath(group);
        try {
            int stage; string revision; TeamEnclosure plan;
            if(!ReadFrontierWall(path,group,out stage,out revision,out plan) || stage<ringStage) return;
            if(wallPlanPath!=path || wallRevision!=revision) {
                bool next=shared==null || stage>ringStage || wallPlanPath!=path;
                if(next && shared!=null) previousPerimeters.Add(shared);
                shared=plan; wallPlanPath=path; wallPlanStage=stage; wallRevision=revision;
                ringStage=stage;
                if(next || curtain==null) curtain=CurtainWork().Select(LocalSite).ToList();
                else RefreshCurtain();
                enclosed=false;
                Log(tick,"Adopted team enclosure "+stage+" for seats "+String.Join(",",group.Select(k=>k.Owner))+".");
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
                if(shared.TryBypass(x,y,buildings,Terrain,previousPerimeters)) {
                    PublishFrontierWall(); RefreshCurtain();
                    Log(tick,"Updated team wall around obstruction reported by seat "+member+".");
                }
            }
        } catch(IOException) { }
        catch(FormatException) { }
    }

    private bool BypassCurtain(int x,int y,List<Building> buildings)
    {
        var read=layerTerrain ?? Terrain;
        if(frontierName==null || wallPlanPath==null || shared.Keeps.Count<2)
            return shared.TryBypass(x,y,buildings,read,previousPerimeters);
        try {
            if(seat!=shared.Keeps.Min(k=>k.Owner)) {
                SendWallUpdate(wallPlanPath+".request-"+seat,wallRevision+"|"+x+"|"+y+"|"+Guid.NewGuid().ToString("N"));
                return false;
            }
            if(!shared.TryBypass(x,y,buildings,read,previousPerimeters)) return false;
            PublishFrontierWall();
            return true;
        } catch(IOException) {return false;}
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
    {return new Site{X=p.X,Y=p.Y,EndX=p.EndX,EndY=p.EndY,Mapper=p.Mapper,TowerAccess=p.TowerAccess,KeepPost=p.KeepPost};}

    private IEnumerable<TeamEnclosure.Site> CurtainWork()
    {
        var work=shared.WorkFor(seat,frontierBuilders ?? new[]{seat});
        // Build our side first. Let native allies work through their own AIVs
        // before we check their side for gaps. Gates and tower access keep priority.
        return work.OrderBy(s=>s.Mapper==WallMapper && !s.TowerAccess && shared.Keeps.Any(k=>
            k.Owner!=seat && Math.Max(Math.Abs(s.X-k.X),Math.Abs(s.Y-k.Y)) <
                Math.Max(Math.Abs(s.X-home.X),Math.Abs(s.Y-home.Y))));
    }

    private void RefreshCurtain()
    {
        var existing=curtain.ToDictionary(s=>Tuple.Create(s.X,s.Y,s.Mapper));
        curtain=CurtainWork().Select(p=>{
            Site s;
            return existing.TryGetValue(Tuple.Create(p.X,p.Y,p.Mapper),out s)?s:LocalSite(p);
        }).ToList();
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
    private bool Reserved(int x,int y)
    {
        return FrontierResourceReserved(x,y) || FrontierMoatGroundReserved(x,y) || (previousPerimeters.Any(p=>p.Reserved(x,y)) || shared!=null && shared.Reserved(x,y)) ||
            frontierEarlyPost!=null && frontierEarlyPost.Any(s=>Math.Abs(s.X-x)<=3 && Math.Abs(s.Y-y)<=3) ||
            curtain.Any(s=>Math.Abs(s.X-x)<=3 && Math.Abs(s.Y-y)<=3);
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
            .ThenBy(s=>s.Tries>=6?1:0).ThenBy(s=>IsStoneGateMapper(s.Mapper)?0:1).ThenBy(s=>s.Tries);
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
                prioritizeLookout && s.Mapper==LookoutTowerMapper && !s.KeepPost ? 2 : CastleTowerMapper(s.Mapper) ? 3 : s.TowerAccess ? 4 : s.Mapper==StairMapper ? 5 : IsStoneGateMapper(s.Mapper) ? 6 : 7;
        };
        return work
            .OrderBy(s=>LayerRepairSite(s) && IsStoneGateMapper(s.Mapper) ? 0 :
                LayerRepairSite(s) && s.Mapper==WallMapper && !s.TowerAccess ? 1 : 2)
            .ThenBy(s=>preferTowersFirst && isFirstCluster(s)?0:1)
            .ThenBy(s=>ring1Mode ? 0 : (shared!=null && (s.Mapper==WallMapper && !s.TowerAccess || IsStoneGateMapper(s.Mapper))?0:1))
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
    private bool GatePassageOpen(int gx,int gy,int mapper,int gateId)
    {
        if(!IsStoneGateMapper(mapper) || !GameWorld.ContainsCoordinate(gx,gy))return false;
        int dx=mapper==GateEastWestMapper?1:0,dy=1-dx;
        int forward=dx==1?0x04:0x10,back=dx==1?0x40:0x01;
        // Native small gatehouses keep path_connection_layer > 0 even when locked (or locked by an ally).
        // Require the standing gate footprint at the planned center/orientation and both reciprocal doorway links.
        for(int step=-3;step<=3;step++) {
            int px=gx+dx*step,py=gy+dy*step;
            if(!GameWorld.ContainsCoordinate(px,py))return false;
            var t=layerTerrain(px,py);
            if(t.path_connection_layer<=0 || (t.logic_layer&MoatFlag)!=0 ||
                t.structure_layer!=0 && t.structure_layer!=gateId ||
                t.structure_layer!=gateId && TeamEnclosure.Wall(t))return false;
            if((step==-2 || step==0 || step==2) && t.structure_layer!=gateId)return false;
            if(step<3 && (t.path_linkage_layer&forward)==0 || step>-3 && (t.path_linkage_layer&back)==0)return false;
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
        int dx=mapper==GateEastWestMapper?1:0,dy=1-dx;
        int wrongMask=dx==1?(0x01|0x10):(0x04|0x40);
        for(int step=-2;step<=2;step+=2) {
            int px=gx+dx*step,py=gy+dy*step;
            if(!GameWorld.ContainsCoordinate(px,py) || read(px,py).structure_layer!=gateId)return false;
        }
        // Reject a gatehouse whose open passage links run along the perpendicular axis.
        int px1=gx+dy*2,py1=gy+dx*2,px2=gx-dy*2,py2=gy-dx*2;
        if(GameWorld.ContainsCoordinate(px1,py1) && read(px1,py1).structure_layer==gateId &&
            (read(px1,py1).path_linkage_layer & wrongMask)!=0)return false;
        if(GameWorld.ContainsCoordinate(px2,py2) && read(px2,py2).structure_layer==gateId &&
            (read(px2,py2).path_linkage_layer & wrongMask)!=0)return false;
        return true;
    }
    private bool LayerGateUsable(int gx,int gy,int mapper,List<Building> buildings)
    {
        foreach(var b in buildings) {
            if(!(b.Owner==seat || alliedLords.Contains(b.Owner) ||
                shared!=null && shared.Keeps.Any(k=>k.Owner==b.Owner)))continue;
            if(!TeamEnclosure.Gate(b.Type) || closedWorkerGates.ContainsKey(b.Id))continue;
            if(SupportDistance(b.X+2,b.Y+2,gx,gy)>1 && SupportDistance(b.X,b.Y,gx,gy)>3)continue;
            if(GatePassageOpen(gx,gy,mapper,b.Id)) {
                ObservedOpenGates.Add(GateSiteKey(gx,gy,mapper));
                return true;
            }
        }
        return false;
    }
    private bool Tier1GateStandingDefensively(int gx,int gy,int mapper,List<Building> buildings)
    {
        bool observedBefore=layerObservedOpenGates!=null && layerObservedOpenGates.Contains(GateSiteKey(gx,gy,mapper));
        foreach(var b in buildings) {
            if(!(b.Owner==seat || alliedLords!=null && alliedLords.Contains(b.Owner) ||
                shared!=null && shared.Keeps.Any(k=>k.Owner==b.Owner)))continue;
            if(!TeamEnclosure.Gate(b.Type))continue;
            if(SupportDistance(b.X+2,b.Y+2,gx,gy)>1 && SupportDistance(b.X,b.Y,gx,gy)>3)continue;
            if(!GateFootprintAligned(gx,gy,mapper,b.Id))continue;
            if(closedWorkerGates!=null && closedWorkerGates.ContainsKey(b.Id) || observedBefore || (!peaceActive && b.Owner==seat))
                return true;
        }
        return false;
    }
    private bool CurtainWallBlockedByUnbuiltTower(Site site,List<Building> buildings,bool observedRepair)
    {
        if(site==null || site.Mapper!=WallMapper || site.TowerAccess || observedRepair)return false;
        if(curtain!=null) {
            foreach(var tower in curtain) {
                if(!CastleTowerMapper(tower.Mapper) || tower.Confirmed || tower.Tries>=6)continue;
                if(buildings!=null && buildings.Any(b=>b.Owner==seat &&
                    b.Type==TowerStructureForMapper(tower.Mapper) &&
                    Math.Abs(b.X-tower.X)<=3 && Math.Abs(b.Y-tower.Y)<=3))continue;
                if(InTowerFootprint(site.X,site.Y,tower.X,tower.Y,tower.Mapper))return true;
            }
        }
        return false;
    }
    private bool CurtainWallBlockedByUnbuiltGate(Site site,List<Building> buildings,bool observedRepair)
    {
        if(shared==null || site.Mapper!=WallMapper || site.TowerAccess)return false;
        var allGates=shared.Sites.Where(g=>IsStoneGateMapper(g.Mapper)).ToList();
        var unbuilt=allGates.Where(g=>!LayerGateUsable(g.X,g.Y,g.Mapper,buildings)).ToList();
        if(unbuilt.Count==0)return false;
        // Tier 2 (outer ring) strictly requires all planned replacement gates to be physically
        // standing and open before closing outer crossings.
        if(previousPerimeters.Count>0) {
            if(unbuilt.Any(g=>SupportDistance(site.X,site.Y,g.X,g.Y)<=3))return true;
            return !observedRepair;
        }
        // Tier 1: never draw wall tiles inside an unbuilt/misoriented gate's 5x5 footprint,
        // but do not let a standing aligned defensive gate (closed under combat or previously
        // observed open) freeze completion of the remaining curtain walls.
        var blocking=unbuilt.Where(g=>!Tier1GateStandingDefensively(g.X,g.Y,g.Mapper,buildings)).ToList();
        if(blocking.Count==0)return false;
        if(blocking.Any(g=>SupportDistance(site.X,site.Y,g.X,g.Y)<=3))return true;
        if(observedRepair)return false;
        bool hasWorkingGate=allGates.Any(g=>LayerGateUsable(g.X,g.Y,g.Mapper,buildings) ||
            Tier1GateStandingDefensively(g.X,g.Y,g.Mapper,buildings));
        Func<TeamEnclosure.Site,bool> redundantFailed=g=>hasWorkingGate && curtain!=null &&
            curtain.Any(c=>IsStoneGateMapper(c.Mapper) && c.X==g.X && c.Y==g.Y && c.Tries>=6);
        var required=blocking.Where(g=>!redundantFailed(g)).ToList();
        if(required.Count==0)return false;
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
    private void FinalizePerimeterEnclosure(int tick, List<Building> buildings)
    {
        if (shared == null || curtain == null || drawing != null) return;
        var read = layerTerrain ?? Terrain;
        bool complete = shared.IsClosed(buildings, read);
        if (complete && !enclosed) {
            var friendlyForts = buildings.Where(b => shared.Keeps.Any(k => k.Owner == b.Owner) &&
                (TeamEnclosure.Gate(b.Type) || TeamEnclosure.Tower(b.Type))).ToDictionary(b => b.Id, b => b.Owner);
            var contributions = new Dictionary<int, int>();
            foreach (var wallSite in curtain.Where(p => p.Mapper == WallMapper && !p.TowerAccess)) {
                var tile = read(wallSite.X, wallSite.Y);
                int owner = 0;
                if (!friendlyForts.TryGetValue(tile.structure_layer, out owner) && StandingWall(tile))
                    owner = tile.wall_owner_layer + 1;
                if (owner != 0 && shared.Keeps.Any(k => k.Owner == owner)) {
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
        FinalizePerimeterEnclosure(tick,buildings);
        var friendlyForts=shared==null ? null : buildings.Where(b=>shared.Keeps.Any(k=>k.Owner==b.Owner) &&
            (TeamEnclosure.Gate(b.Type) || TeamEnclosure.Tower(b.Type))).ToDictionary(b=>b.Id,b=>b.Owner);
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
        var orderedWork=FrontierCurtainWork(own,remainingPeace,fullDefenseFunded,preferTowersFirst).ToList();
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
                if(sealingFallback && (observedRepair || !(wall && !site.TowerAccess || IsStoneGateMapper(mapper))))continue;
                if(site.Next>tick && (!observedRepair || site.Tries>=2)) continue;
                if(immediateOnly && (SupportDistance(site.X,site.Y,home.X,home.Y)>26 ||
                    wall && !site.TowerAccess))continue;
                var tile=read(site.X,site.Y);
                bool exists=mapper==StairMapper ? TeamEnclosure.Stair(tile) :
                    crenel ? OwnCrenel(tile,seat) :
                    wall ? (shared==null ? StandingWall(tile) :
                    TeamEnclosure.SolidWall(tile) && shared.Keeps.Any(k=>k.Owner==tile.wall_owner_layer+1) || friendlyForts.ContainsKey(tile.structure_layer)) :
                    CastleTowerMapper(mapper) ? own.Any(b=>b.Type==TowerStructureForMapper(mapper) && Math.Abs(b.X-site.X)<=3 && Math.Abs(b.Y-site.Y)<=3) : LayerGatePresent(site,buildings);
                if (exists) {
                    if(!site.Confirmed && (!wall || !curtain.Any(s=>s.Mapper==WallMapper && s.Confirmed)))
                        Log(tick,(crenel?"Crenellation":wall?"Wall":CastleTowerMapper(mapper)?"Tower":mapper==StairMapper?"Stairs":"Gatehouse")+" standing at "+site.X+","+site.Y);
                    if(IsStoneGateMapper(mapper))LayerGateUsable(site.X,site.Y,mapper,buildings);
                    ObserveLayerSite(site);site.Confirmed=true; site.Tries=0; site.Next=tick+1200; continue;
                }
                site.Confirmed=false;
                // Contested-Zone Clearance FSM (b1cba4cf calibrated Euclidean distance; headless-safe):
                // pause normal builds through R_clear / VerifyClear(300t), and pause active breach repairs while
                // enemies remain inside R_native_block_cal (registering the sector for clearance sortie dispatch).
                if(frontierName!=null && IsBuildSiteContestedByClearance(tick,site.X,site.Y,site.Mapper,0,observedAllEnemyUnits ?? observedEnemyTroops,observedRepair)) {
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
                if(frontierName!=null && site.Tries>=2 &&
                    HasEnemyNearBuildProblemBand(site.X,site.Y,site.Mapper,observedAllEnemyUnits ?? observedEnemyTroops)) {
                    ReportBuildSiteProblemBuild(tick,site.X,site.Y,site.Mapper,0);
                    site.Next=0;
                    enemyPausedBreach=true;
                    continue;
                }
                if(wall && !site.TowerAccess && RepairWallWouldTrapInterior(site,buildings))continue;
                if(!FrontierAccessReady(site,own))continue;
                if(CurtainWallBlockedByUnbuiltGate(site,buildings,observedRepair))continue;
                if(CurtainWallBlockedByUnbuiltTower(site,buildings,observedRepair))continue;
                if(!observedRepair && curtainDeferred && (wall && !site.TowerAccess || IsStoneGateMapper(mapper)))continue;
                // Once a priority climbable tower stands while saving stone to seal the curtain,
                // do not drain stone below the seal threshold on additional unstarted towers.
                if(!observedRepair && curtainDeferred && hasClimbableTower && CastleTowerMapper(mapper))continue;
                if(CurtainAccessBlocksInnerOutlet(site)) { site.Next=tick+600; continue; }
                // Never build a new outer wall tile across an existing inner-tier gatehouse outlet.
                if(shared!=null && wall && !site.TowerAccess && previousPerimeters.Count>0 &&
                    RingContainingSite(site)==shared &&
                    previousPerimeters.Any(p=>p.BlocksGateOutlet(site.X,site.Y,false))) {
                    if(tick>=nextBypass) {
                        if(BypassCurtain(site.X,site.Y,buildings))RefreshCurtain();
                        nextBypass=tick+600;
                    }
                    site.Next=tick+600;
                    continue;
                }
                // Each teammate enforces its own surveyed worker routes, even on
                // a revised shared plan published by another lord.
                if(shared!=null && wall && FrontierResourceReserved(site.X,site.Y)) {
                    if(!site.TowerAccess && tick>=nextBypass) {
                        if(BypassCurtain(site.X,site.Y,buildings))RefreshCurtain();
                        nextBypass=tick+600;
                    }
                    site.Next=tick+600;
                    continue;
                }
                if(CurtainSiteBlockedByResourceRoad(site))continue;
                bool onStandingFarm = wall && ((tile.logic_layer & TeamEnclosure.FarmPlotFlag) != 0 ||
                    TeamEnclosure.OnStandingFarmFootprint(buildings, site.X, site.Y));
                if(shared!=null && wall && !site.TowerAccess && tick>=nextBypass &&
                    RingContainingSite(site)==shared &&
                    (tile.structure_layer!=0 || tile.path_connection_layer<=0 || onStandingFarm || site.Tries>=4 && site.Tries%2==0)) {
                    if(BypassCurtain(site.X,site.Y,buildings)) {
                        Log(tick,"Linking the wall around blocked tile "+site.X+","+site.Y+".");
                        RefreshCurtain();
                        nextBypass=tick+180;
                        return false;
                    }
                    nextBypass=tick+180;
                    if(site.Tries>=4)site.Tries++;
                    site.Next=tick+(site.Tries>=6 ? 3600 : 1200);
                    if(site.Tries>=4 || onStandingFarm)continue;
                }
                if (tile.path_connection_layer<=0 || tile.structure_layer!=0 || onStandingFarm || StandingWall(tile) || (shared==null && site.Tries>=6)) continue;
                int cost=(wall || crenel)?1:mapper==StairMapper?6:mapper==SquareTowerMapper?35:mapper==RoundTowerMapper?40:10;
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
                LogEstateOrder(tick,hud,observedRepair ? "breach repair" : immediateOnly ? "close-threat fortification" : "curtain fortification",
                    mapper,site.X,site.Y,"assigned site at keep distance "+SupportDistance(site.X,site.Y,home.X,home.Y));
                if(wall || crenel || mapper==StairMapper) {
                    playerOrders.BeginMapTool((Enums.eMappers)mapper);
                    drawing=site; drawPhase=0; MouseX=site.X; MouseY=site.Y;
                } else playerOrders.PlaceMapTool((Enums.eMappers)mapper,site.X,site.Y);
                if(observedRepair)
                    Log(tick,"Castle breach repair: "+(IsStoneGateMapper(mapper) ? "replacing destroyed gatehouse" : "re-sealing breached wall")+" at "+site.X+","+site.Y+".");
                site.Tries++;
                site.Next=tick+(observedRepair ? (site.Tries<3 ? 240 : 1200) : shared!=null && site.Tries>=3 ? 1800 : 360);
                nextCurtainBuild=tick+(observedRepair ? 20 : 60);
                return true;
            }
        }
        FinalizePerimeterEnclosure(tick,buildings);
        nextCurtainBuild=tick+(enemyPausedBreach ? 10 : 60);
        return false;
    }
}
