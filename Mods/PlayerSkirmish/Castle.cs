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
        public bool Confirmed,TowerAccess;
    }
    private List<Site> curtain;
    private readonly HashSet<int> alliedLords;
    private TeamEnclosure shared;
    private int nextSharedSurvey=100,nextBypass;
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

    private bool ReadFrontierWall(string path,List<Building> group,out int stage,out string revision,out TeamEnclosure plan)
    {
        stage=0; revision=null; plan=null;
        if(path==null || !File.Exists(path)) return false;
        string[] parts=File.ReadAllText(path).Split('\n');
        Guid id;
        if(parts.Length!=3 || !int.TryParse(parts[0],out stage) || stage<0 || stage>3 || !Guid.TryParse(parts[1],out id))
            throw new InvalidDataException("Invalid Frontier enclosure publication.");
        revision=parts[1];
        plan=TeamEnclosure.Import(parts[2],group);
        return true;
    }

    private void PublishFrontierWall()
    {
        wallRevision=Guid.NewGuid().ToString("N");
        Publish(wallPlanPath,wallPlanStage+"\n"+wallRevision+"\n"+shared.Export());
    }

    private TeamEnclosure FrontierWallPlan(List<Building> group,Building opponent,List<Building> buildings,
        TeamEnclosure previous,int radius,int stage)
    {
        string path=FrontierWallPath(group);
        if(path==null || group.Count==1)
            return previous!=null && !previous.IsClosed(buildings,Terrain) ? null :
                TeamEnclosure.Outer(group,opponent,buildings,Terrain,previous,radius);
        try {
            int existingStage; string revision; TeamEnclosure plan;
            bool published=ReadFrontierWall(path,group,out existingStage,out revision,out plan);
            if(published && existingStage>=stage) {
                if(existingStage!=stage) return null;
                wallPlanPath=path; wallPlanStage=stage; wallRevision=revision;
                return plan;
            }
            if(seat!=group.Min(k=>k.Owner) || published && existingStage+1!=stage ||
                previous!=null && !previous.IsClosed(buildings,Terrain)) return null;
            plan=TeamEnclosure.Outer(group,opponent,buildings,Terrain,previous,radius);
            if(plan==null) return null;
            string nextRevision=Guid.NewGuid().ToString("N");
            Publish(path,stage+"\n"+nextRevision+"\n"+plan.Export());
            wallPlanPath=path; wallPlanStage=stage; wallRevision=nextRevision;
            return plan;
        } catch(IOException) {return null;}
        catch(FormatException) {return null;}
    }

    private void SyncFrontierWalls(int tick,List<Building> buildings)
    {
        if(frontierName==null || councilFile==null || tick%60!=0 || drawing!=null) return;
        var keeps=buildings.Where(k=>k.Type>=40 && k.Type<=44 && frontierBuilders.Contains(k.Owner));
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
                if(shared.TryBypass(x,y,buildings,Terrain)) {
                    PublishFrontierWall(); RefreshCurtain();
                    Log(tick,"Updated team wall around obstruction reported by seat "+member+".");
                }
            }
        } catch(IOException) { }
        catch(FormatException) { }
    }

    private bool BypassCurtain(int x,int y,List<Building> buildings)
    {
        if(frontierName==null || wallPlanPath==null || shared.Keeps.Count<2)
            return shared.TryBypass(x,y,buildings,Terrain);
        try {
            if(seat!=shared.Keeps.Min(k=>k.Owner)) {
                Publish(wallPlanPath+".request-"+seat,wallRevision+"|"+x+"|"+y+"|"+Guid.NewGuid().ToString("N"));
                return false;
            }
            if(!shared.TryBypass(x,y,buildings,Terrain)) return false;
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
            var opponent=buildings.Where(b=>b.Type>=40 && b.Type<=44 && Opposes(b.Owner))
                .OrderBy(b=>group.Min(k=>Math.Max(Math.Abs(k.X-b.X),Math.Abs(k.Y-b.Y)))).ThenBy(b=>b.Owner).FirstOrDefault();
            shared=FrontierWallPlan(group,opponent,buildings,null,12,0);
        } else shared=TeamEnclosure.Plan(home,keeps,enemy,buildings,Terrain);
        if(shared==null) return false;
        curtain=CurtainWork().Select(LocalSite).ToList();
        Log(tick,"Team enclosure for seats "+String.Join(", ",shared.Keeps.Select(k=>k.Owner))+
            " with "+shared.NaturalTiles+" terrain tiles, "+shared.ExistingWallTiles+
            " allied fortification tiles and "+curtain.Count(s=>s.Mapper==110)+" tower sites.");
        return true;
    }
    private static Site LocalSite(TeamEnclosure.Site p)
    {return new Site{X=p.X,Y=p.Y,EndX=p.EndX,EndY=p.EndY,Mapper=p.Mapper,TowerAccess=p.TowerAccess};}

    private IEnumerable<TeamEnclosure.Site> CurtainWork()
    {
        var work=shared.WorkFor(seat,frontierBuilders ?? new[]{seat});
        // Build our side first. Let native allies work through their own AIVs
        // before we check their side for gaps. Gates and tower access keep priority.
        return work.OrderBy(s=>s.Mapper==25 && !s.TowerAccess && shared.Keeps.Any(k=>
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
        // Wall dragging reads the tile last passed to RunTick as well as the mapper cursor.
        int mouse=drawPhase==0 ? 0 : drawPhase==1 ? 1 : drawPhase==2 ? 2 : 3;
        E.DLL_MapAction(drawing.Mapper,MouseX,MouseY,0,seat,true,true,mouse);
        if(drawing.Mapper==27 && drawPhase==1) {MouseX=drawing.EndX;MouseY=drawing.EndY;}
        if (++drawPhase==4) { drawing=null; MouseX=MouseY=-1; }
    }

    private List<Site> Layout(int forward,int across,int width)
    {
        var sites=new List<Site>();
        Action<int,int,int> add=(d,w,m)=>sites.Add(new Site {
            X=home.X+frontX*d-frontY*(w+across), Y=home.Y+frontY*d+frontX*(w+across), Mapper=m
        });
        add(forward,0,frontX!=0?145:144);
        add(forward,-width,110); add(forward,width,110);
        for(int side=-1;side<=1;side+=2) {
            for(int w=4;w<=width-2;w++) add(forward,w*side,25);
            for(int d=forward-2;d>=forward-9;d--) add(d,width*side,25);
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
                score+=value*(s.Mapper==25?1:5);
            }
            score=100*score/(sites.Count+12)-Math.Abs(offset);
            if(score>best) {best=score;curtain=sites;}
        }
        Log(tick,"Castle front planned around gate at "+curtain[0].X+","+curtain[0].Y+" with two flanking towers.");
    }
    private bool Reserved(int x,int y)
    {
        return (previousPerimeters.Any(p=>p.Reserved(x,y)) || shared!=null && shared.Reserved(x,y)) ||
            curtain.Any(s=>Math.Abs(s.X-x)<=3 && Math.Abs(s.Y-y)<=3);
    }
    private bool BuildCurtain(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings)
    {
        if (tick<600 || tick%60!=0 || Count(counts,26)==0) return false;
        var friendlyForts=shared==null ? null : buildings.Where(b=>shared.Keeps.Any(k=>k.Owner==b.Owner) &&
            (TeamEnclosure.Gate(b.Type) || TeamEnclosure.Tower(b.Type))).ToDictionary(b=>b.Id,b=>b.Owner);
        if(shared!=null && !enclosed && tick%6000==0) {
            var pending=curtain.Where(s=>s.Mapper==25 && !s.Confirmed).ToList();
            if(pending.Count>0) Log(tick,"Team walls awaiting construction: "+pending.Count+", stone "+hud->resources[4]+
                ", first sites "+String.Join(" ",pending.Take(3).Select(s=>s.X+","+s.Y+" ("+s.Tries+" attempts)"))+".");
        }
        foreach(var site in curtain) {
            if(site.Next>tick) continue;
            int mapper=site.Mapper;
            bool wall=mapper==25;
            var tile=Terrain(site.X,site.Y);
            bool exists=mapper==27 ? shared!=null && TeamEnclosure.Stair(tile) : wall ? (shared==null ? StandingWall(tile) :
                StandingWall(tile) && shared.Keeps.Any(k=>k.Owner==tile.wall_owner_layer+1) || friendlyForts.ContainsKey(tile.structure_layer)) :
                own.Any(b=>(mapper==110 ? b.Type==74 : TeamEnclosure.Gate(b.Type)) &&
                    Math.Abs(b.X-site.X)<=3 && Math.Abs(b.Y-site.Y)<=3);
            if (exists) {
                if(!site.Confirmed && (!wall || !curtain.Any(s=>s.Mapper==25 && s.Confirmed)))
                    Log(tick,(wall?"Wall":mapper==110?"Tower":mapper==27?"Stairs":"Gatehouse")+" standing at "+site.X+","+site.Y);
                site.Confirmed=true; site.Next=tick+1200; continue;
            }
            site.Confirmed=false;
            if(shared!=null && wall && !site.TowerAccess && tick>=nextBypass && (site.Tries>=4 || tile.structure_layer!=0 || tile.path_connection_layer<=0)) {
                if(BypassCurtain(site.X,site.Y,buildings)) {
                    Log(tick,"Linking the wall around blocked tile "+site.X+","+site.Y+".");
                    RefreshCurtain();
                    nextBypass=tick+180;
                    return false;
                }
                site.Next=tick+600;
            }
            if (tile.path_connection_layer<=0 || tile.structure_layer!=0 || StandingWall(tile) || (shared==null && site.Tries>=6)) continue;
            int cost=wall?1:mapper==27?6:10;
            if(hud->resources[4]<cost) {
                if(hud->gold>(threatCount>=8?220:140) && tick%180==0) {
                    playerOrders.Buy(Enums.Goods.STORED_STONE_BLOCKS);
                    return true;
                }
                continue;
            }
            E.DLL_StartMapAction(mapper);
            if(wall || mapper==27) {
                drawing=site; drawPhase=0; MouseX=site.X; MouseY=site.Y;
            } else E.DLL_MapAction(mapper,site.X,site.Y,0,seat,true,false,1);
            site.Tries++;
            site.Next=tick+(shared!=null && site.Tries>=3 ? 1800 : 360);
            return true;
        }
        bool complete=shared!=null && shared.IsClosed(buildings,Terrain);
        if(complete && !enclosed) {
            var contributions=new Dictionary<int,int>();
            foreach(var wallSite in curtain.Where(p=>p.Mapper==25 && !p.TowerAccess)) {
                var tile=Terrain(wallSite.X,wallSite.Y);
                int owner;
                if(!friendlyForts.TryGetValue(tile.structure_layer,out owner) && StandingWall(tile))
                    owner=tile.wall_owner_layer+1;
                if(owner!=0 && shared.Keeps.Any(k=>k.Owner==owner))
                    contributions[owner]=Count(contributions,owner)+1;
                else {
                    wallSite.Confirmed=false;
                    wallSite.Next=tick;
                    complete=false;
                }
            }
            if(complete) Log(tick,"Assigned perimeter complete around "+shared.Keeps.Count+" keeps. Standing perimeter tiles by seat: "+
                String.Join(", ",contributions.OrderBy(pair=>pair.Key).Select(pair=>pair.Key+"="+pair.Value))+".");
        }
        enclosed=complete;
        return false;
    }
}
