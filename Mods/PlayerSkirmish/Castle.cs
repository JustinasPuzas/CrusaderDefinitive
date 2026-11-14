using System;
using System.Collections.Generic;
using System.Linq;
using E = EngineInterface;

public sealed unsafe partial class Captain
{
    private sealed class Site
    {
        public int X,Y,Mapper,Tries,Next;
        public bool Confirmed;
    }
    private List<Site> curtain;
    private Site drawing;
    private int drawPhase;
    private int frontX, frontY;
    private static bool WallOrBuilding(E.LogicDebugInfo cell)
    { return cell.structure_layer!=0 || StandingWall(cell); }
    private static bool StandingWall(E.LogicDebugInfo cell)
    { return cell.wall_gfx_layer!=0 && cell.height_layer>cell.default_height_layer; }

    private void DrawWall()
    {
        // Wall dragging reads the tile last passed to RunTick as well as the mapper cursor.
        int mouse=drawPhase==0 ? 0 : drawPhase==1 ? 1 : drawPhase==2 ? 2 : 3;
        E.DLL_MapAction(25,drawing.X,drawing.Y,0,seat,true,true,mouse);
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
        return curtain.Any(s=>Math.Abs(s.X-x)<=3 && Math.Abs(s.Y-y)<=3);
    }
    private bool BuildCurtain(int tick,E.PlayStateReturnData* hud,List<Building> own)
    {
        if (curtain==null) ChooseLayout(tick);
        if (tick<600 || tick%60!=0 || Count(counts,26)==0) return false;
        foreach(var site in curtain) {
            if(site.Next>tick) continue;
            int mapper=site.Mapper;
            bool wall=mapper==25;
            var tile=Terrain(site.X,site.Y);
            bool exists=wall ? StandingWall(tile) :
                own.Any(b=>(mapper==110 ? b.Type==74 : (b.Type>=45 && b.Type<=48 || b.Type>=127 && b.Type<=134)) &&
                    Math.Abs(b.X-site.X)<=3 && Math.Abs(b.Y-site.Y)<=3);
            if (exists) {
                if(!site.Confirmed && (!wall || !curtain.Any(s=>s.Mapper==25 && s.Confirmed)))
                    Log(tick,(wall?"Wall":mapper==110?"Tower":"Gatehouse")+" standing at "+site.X+","+site.Y);
                site.Confirmed=true; site.Next=tick+1200; continue;
            }
            site.Confirmed=false;
            if (tile.path_connection_layer<=0 || tile.structure_layer!=0 || site.Tries>=6) continue;
            int cost=wall?1:10;
            if(hud->resources[4]<cost) {
                if(hud->gold>(threatCount>=8?220:140) && tick%180==0) {
                    playerOrders.Buy(Enums.Goods.STORED_STONE_BLOCKS);
                    return true;
                }
                continue;
            }
            E.DLL_StartMapAction(mapper);
            if(wall) {
                drawing=site; drawPhase=0; MouseX=site.X; MouseY=site.Y;
            } else E.DLL_MapAction(mapper,site.X,site.Y,0,seat,true,false,1);
            site.Next=tick+360; site.Tries++;
            return true;
        }
        return false;
    }
}
