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
    private readonly HashSet<int> alliedLords;
    private HashSet<int> sharedRoad;
    private int sharedAlly;
    private bool enclosed;
    private Site drawing;
    private int drawPhase;
    private int frontX, frontY;
    private static bool WallOrBuilding(E.LogicDebugInfo cell)
    { return cell.structure_layer!=0 || StandingWall(cell); }
    private static bool StandingWall(E.LogicDebugInfo cell)
    { return cell.wall_gfx_layer!=0 && cell.height_layer>cell.default_height_layer; }

    private static bool Gate(int type)
    { return type>=45 && type<=48 || type>=127 && type<=134; }

    private bool FriendlyWall(E.LogicDebugInfo cell,int ally)
    {
        // Building owners are one-based. The tile layer stores the zero-based player index.
        return StandingWall(cell) && (cell.wall_owner_layer==seat-1 || cell.wall_owner_layer==ally-1);
    }

    private List<Site> SharedRing(int tick,Building ally,List<Building> buildings)
    {
        const int margin=12, maximumMargin=48;
        int left=Math.Min(home.X,ally.X)-margin, right=Math.Max(home.X,ally.X)+margin;
        int top=Math.Min(home.Y,ally.Y)-margin, bottom=Math.Max(home.Y,ally.Y)+margin;
        int minX=left-maximumMargin+margin,maxX=right+maximumMargin-margin;
        int minY=top-maximumMargin+margin,maxY=bottom+maximumMargin-margin;
        // Expand individual sides past native outbuildings, trees and deposits.
        // After changing an edge, check the two newly extended sides as well.
        Func<int,int,bool> clear=(x,y)=>{var t=Terrain(x,y);return OpenGround(t) || FriendlyWall(t,ally.Owner);};
        for(;;) {
            if(left<minX || right>maxX || top<minY || bottom>maxY || left<1 || top<1 || right>798 || bottom>798) {
                Log(tick,"No clear outer wall around allied lord "+ally.Owner+" within the building budget.");
                return null;
            }
            bool west=true,east=true,north=true,south=true;
            for(int x=left;x<=right;x++){north&=clear(x,top); south&=clear(x,bottom);}
            for(int y=top;y<=bottom;y++){west&=clear(left,y); east&=clear(right,y);}
            if(west && east && north && south) break;
            if(!west) left--; if(!east) right++; if(!north) top--; if(!south) bottom++;
        }
        int cx=(left+right)/2, cy=(top+bottom)/2;
        bool eastWest=Math.Abs(enemy.X-cx)>=Math.Abs(enemy.Y-cy);
        int gx=eastWest ? (enemy.X<cx?left:right) : cx;
        int gy=eastWest ? cy : (enemy.Y<cy?top:bottom);
        bool foundGate=false;
        int span=eastWest ? bottom-top : right-left;
        for(int index=0;index<span-6;index++) {
            int offset=(index+1)/2*(index%2==0?1:-1);
            int x=eastWest?gx:cx+offset, y=eastWest?cy+offset:gy;
            bool fits=true;
            for(int d=-3;fits && d<=3;d++) for(int w=-3;fits && w<=3;w++) fits=OpenGround(Terrain(x+d,y+w));
            if(fits) {gx=x;gy=y;foundGate=true;break;}
        }
        if(!foundGate) return null;
        var sites=new List<Site>{new Site{X=gx,Y=gy,Mapper=eastWest?145:144}};
        Action<int,int> wall=(x,y)=>{if(x!=gx || y!=gy) sites.Add(new Site{X=x,Y=y,Mapper=25});};
        for(int x=left;x<=right;x++) { wall(x,top); wall(x,bottom); }
        for(int y=top+1;y<bottom;y++) { wall(left,y); wall(right,y); }
        // Water between two otherwise clear perimeter edges can split the interior.
        // Require a walkable route between the outside of each keep and the gate.
        var previous=new Dictionary<int,int>();
        var queue=new Queue<int>();
        int gateInsideX=gx+(gx==left?1:gx==right?-1:0), gateInsideY=gy+(gy==top?1:gy==bottom?-1:0);
        int start=gateInsideX*800+gateInsideY;
        queue.Enqueue(start); previous.Add(start,-1);
        var allyGates=buildings.Where(b=>b.Owner==ally.Owner && Gate(b.Type)).ToList();
        var allyEntrances=new HashSet<int>(allyGates.Select(b=>b.Id)){ally.Id};
        int homeEnd=-1,allyEnd=-1;
        while(queue.Count!=0) {
            int key=queue.Dequeue();
            int x=key/800,y=key%800;
            if(x<=left || x>=right || y<=top || y>=bottom) continue;
            var tile=Terrain(x,y);
            if(tile.path_connection_layer<=0) continue;
            if(homeEnd<0 && tile.structure_layer==home.Id) homeEnd=key;
            if(allyEnd<0 && allyEntrances.Contains(tile.structure_layer)) allyEnd=key;
            bool open=!StandingWall(tile) && tile.structure_layer==0;
            if(homeEnd<0 && open && Math.Max(Math.Abs(x-home.X),Math.Abs(y-home.Y))<=5) homeEnd=key;
            if(allyEnd<0 && open && (Math.Max(Math.Abs(x-ally.X),Math.Abs(y-ally.Y))<=5 ||
                allyGates.Any(g=>Math.Max(Math.Abs(x-(g.X+3)),Math.Abs(y-(g.Y+3)))<=5))) allyEnd=key;
            if(homeEnd>=0 && allyEnd>=0) {
                sharedRoad=new HashSet<int>();
                foreach(int end in new[]{homeEnd,allyEnd})
                    for(int p=end;p!=-1;p=previous[p]) {
                        if(Math.Max(Math.Abs(p/800-home.X),Math.Abs(p%800-home.Y))>12) ReserveRoad(p/800,p%800);
                    }
                for(int i=-6;i<=6;i++) ReserveRoad(gx+(eastWest?i:0),gy+(eastWest?0:i));
                return sites;
            }
            if(StandingWall(tile)) continue;
            foreach(int delta in Neighbours) {
                int next=key+delta;
                if(previous.ContainsKey(next)) continue;
                previous.Add(next,key); queue.Enqueue(next);
            }
        }
        Log(tick,"No shared gate approach connects both keeps.");
        return null;
    }
    private static readonly int[] Neighbours={-800,800,-1,1};
    private void ReserveRoad(int x,int y)
    {
        for(int dx=-3;dx<=3;dx++) for(int dy=-3;dy<=3;dy++) sharedRoad.Add((x+dx)*800+y+dy);
    }

    private static bool OpenGround(E.LogicDebugInfo tile)
    {
        return tile.path_connection_layer>0 && tile.structure_layer==0 && !StandingWall(tile) &&
            tile.town_stone_value==0 && tile.town_iron==0;
    }

    private bool ChooseSharedCurtain(int tick,List<Building> buildings)
    {
        if(alliedLords.Count==0) return false;
        foreach(var ally in buildings.Where(b=>alliedLords.Contains(b.Owner) && b.Type>=40 && b.Type<=44)
            .OrderBy(b=>Math.Max(Math.Abs(b.X-home.X),Math.Abs(b.Y-home.Y)))) {
            if(Math.Max(Math.Abs(ally.X-home.X),Math.Abs(ally.Y-home.Y))>64) break;
            var sites=SharedRing(tick,ally,buildings);
            if(sites==null) continue;
            sharedAlly=ally.Owner; curtain=sites;
            Log(tick,"Shared enclosure with lord "+sharedAlly+" around keeps "+home.X+","+home.Y+" and "+
                ally.X+","+ally.Y+", bounds "+sites.Min(s=>s.X)+","+sites.Min(s=>s.Y)+" to "+
                sites.Max(s=>s.X)+","+sites.Max(s=>s.Y)+", gate at "+sites[0].X+","+sites[0].Y+".");
            return true;
        }
        return false;
    }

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
        return (sharedRoad!=null && sharedRoad.Contains(x*800+y)) ||
            curtain.Any(s=>Math.Abs(s.X-x)<=3 && Math.Abs(s.Y-y)<=3);
    }
    private bool BuildCurtain(int tick,E.PlayStateReturnData* hud,List<Building> own,List<Building> buildings)
    {
        if (tick<600 || tick%60!=0 || Count(counts,26)==0) return false;
        var alliedGateTiles=sharedAlly==0 ? null : new HashSet<int>(
            buildings.Where(b=>(b.Owner==seat || b.Owner==sharedAlly) && Gate(b.Type)).Select(b=>b.Id));
        foreach(var site in curtain) {
            if(site.Next>tick) continue;
            int mapper=site.Mapper;
            bool wall=mapper==25;
            var tile=Terrain(site.X,site.Y);
            bool exists=wall ? (sharedAlly==0 ? StandingWall(tile) : FriendlyWall(tile,sharedAlly) || alliedGateTiles.Contains(tile.structure_layer)) :
                own.Any(b=>(mapper==110 ? b.Type==74 : Gate(b.Type)) &&
                    Math.Abs(b.X-site.X)<=3 && Math.Abs(b.Y-site.Y)<=3);
            if (exists) {
                if(!site.Confirmed && (!wall || !curtain.Any(s=>s.Mapper==25 && s.Confirmed)))
                    Log(tick,(wall?"Wall":mapper==110?"Tower":"Gatehouse")+" standing at "+site.X+","+site.Y);
                site.Confirmed=true; site.Next=tick+1200; continue;
            }
            site.Confirmed=false;
            if (tile.path_connection_layer<=0 || tile.structure_layer!=0 || StandingWall(tile) || (sharedAlly==0 && site.Tries>=6)) continue;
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
            site.Tries++;
            site.Next=tick+(sharedAlly!=0 && site.Tries>=3 ? 1800 : 360);
            return true;
        }
        bool complete=sharedAlly!=0 && curtain.All(s=>s.Confirmed);
        if(complete && !enclosed) Log(tick,"Both keeps enclosed by a continuous curtain and gatehouse.");
        enclosed=complete;
        return false;
    }
}
