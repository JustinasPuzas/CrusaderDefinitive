using System;
using System.Collections.Generic;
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
    private static bool WallOrBuilding(E.LogicDebugInfo cell)
    { return cell.structure_layer!=0 || StandingWall(cell); }
    private static bool StandingWall(E.LogicDebugInfo cell)
    { return cell.wall_gfx_layer!=0 && cell.height_layer>cell.default_height_layer; }

    private bool TrySharedCurtain(int tick,List<Building> buildings,E.PlayStateReturnData* hud)
    {
        var keeps=AlliedKeeps(buildings,hud);
        shared=TeamEnclosure.Plan(home,keeps,enemy,buildings,Terrain);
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
        var work=shared.WorkFor(seat,new[]{seat});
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
        return (shared!=null && shared.Reserved(x,y)) ||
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
                if(shared.TryBypass(site.X,site.Y,buildings,Terrain)) {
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
        bool complete=shared!=null && curtain.Where(s=>s.Mapper!=110 && s.Mapper!=27 && !s.TowerAccess).All(s=>s.Confirmed);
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
            if(complete) Log(tick,"Team enclosure complete around "+shared.Keeps.Count+" keeps. Standing perimeter tiles by seat: "+
                String.Join(", ",contributions.OrderBy(pair=>pair.Key).Select(pair=>pair.Key+"="+pair.Value))+".");
        }
        enclosed=complete;
        return false;
    }
}
