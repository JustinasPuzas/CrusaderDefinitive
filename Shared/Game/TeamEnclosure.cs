using System;
using System.Collections.Generic;
using System.Linq;
using E = EngineInterface;

namespace Crusader.Game
{
    // A contour consists of paid structures, existing allied defenses and permanent
    // terrain. A ford is walkable even though the mapper will not build a wall on it.
    public sealed class TeamEnclosure
    {
        public sealed class Site
        {
            public int X, Y, Mapper;
            public bool KeepPost, TowerAccess;
            public int EndX,EndY;
            internal Site ForTower;
        }

        public readonly List<Site> Sites = new List<Site>();
        public readonly List<Building> Keeps;
        public int NaturalTiles, ExistingWallTiles;
        private readonly HashSet<int> reserved = new HashSet<int>();
        private Bounds boundary;
        private const int Width = GameWorld.NativeWidth;
        private const int River = 0x100000, Ford = 0x200000, Sea = 1, Cliff = 0x80;
        private static readonly int[] Neighbours = {-Width, Width, -1, 1};
        private static int Key(int x,int y) {return x*Width+y;}
        private static int Distance(int x,int y,int a,int b) {return Math.Max(Math.Abs(x-a),Math.Abs(y-b));}
        private TeamEnclosure(List<Building> keeps) {Keeps=keeps;}
        public bool Reserved(int x,int y) {return reserved.Contains(Key(x,y));}
        // Only pass seats which actually run a wall-building controller. A native CPU
        // contributes its existing castle but cannot consume a player build order.
        public IEnumerable<Site> WorkFor(int seat, IEnumerable<int> activeBuilders)
        {
            var active=new HashSet<int>(activeBuilders);
            var builders=Keeps.Where(k=>active.Contains(k.Owner)).OrderBy(k=>k.Owner).ToList();
            if(!builders.Any(k=>k.Owner==seat)) yield break;
            foreach(var site in Sites) {
                var anchor=site.ForTower ?? site;
                var builder=builders.OrderBy(k=>Distance(k.X,k.Y,anchor.X,anchor.Y)).First();
                if(builder.Owner==seat) yield return site;
            }
        }
        public static bool Wall(E.LogicDebugInfo t)
        {
            // Headless wide matches can have a physical curtain wall before a sprite is available.
            return t.height_layer>t.default_height_layer &&
                (t.wall_gfx_layer!=0 || (t.structure_layer==0 && (t.logic_layer&0x100)!=0));
        }
        public static bool Gate(int type) {return type>=45 && type<=48 || type>=127 && type<=134;}
        public static bool Tower(int type) {return type>=74 && type<=78;}
        public static bool Stair(E.LogicDebugInfo tile)
        {return tile.height_layer>tile.default_height_layer && tile.wall_gfx_layer!=0;}
        public static bool NaturalBarrier(E.LogicDebugInfo t)
        {
            if(t.structure_layer!=0 || t.path_connection_layer!=0 || Wall(t) || (t.logic_layer&Ford)!=0) return false;
            return (t.logic_layer&(River|Sea))!=0 || ((t.logic_layer&Cliff)!=0 && t.default_height_layer>0);
        }

        private sealed class Survey
        {
            private readonly Func<int,int,E.LogicDebugInfo> read;
            private readonly Dictionary<int,E.LogicDebugInfo> tiles=new Dictionary<int,E.LogicDebugInfo>();
            internal readonly Dictionary<int,Building> Forts;
            internal readonly HashSet<int> Owners;
            internal Survey(Func<int,int,E.LogicDebugInfo> read,IList<Building> buildings,List<Building> keeps)
            {
                this.read=read; Owners=new HashSet<int>(keeps.Select(b=>b.Owner));
                Forts=buildings.Where(b=>Owners.Contains(b.Owner) && (Gate(b.Type)||Tower(b.Type))).ToDictionary(b=>b.Id);
            }
            internal E.LogicDebugInfo Tile(int x,int y)
            {
                if(!GameWorld.ContainsCoordinate(x,y)) return new E.LogicDebugInfo();
                int k=Key(x,y); E.LogicDebugInfo t;
                if(!tiles.TryGetValue(k,out t)) {t=read(x,y);tiles.Add(k,t);}
                return t;
            }
            internal bool Friendly(E.LogicDebugInfo t)
            {
                return Forts.ContainsKey(t.structure_layer) || Wall(t) && Owners.Contains(t.wall_owner_layer+1);
            }
            internal bool Open(int x,int y)
            {
                var t=Tile(x,y);
                return t.path_connection_layer>0 && t.structure_layer==0 && !Wall(t) &&
                    (t.logic_layer&(River|Ford|Sea|Cliff|0x1000))==0 && t.town_stone_value==0 && t.town_iron==0;
            }
            internal bool Edge(int x,int y) {var t=Tile(x,y);return NaturalBarrier(t)||Friendly(t)||Open(x,y);}
            internal bool Footprint(int x,int y,int radius)
            {
                for(int i=-radius;i<=radius;i++) for(int j=-radius;j<=radius;j++) if(!Open(x+i,y+j)) return false;
                return true;
            }
        }

        public static TeamEnclosure Plan(Building home,IEnumerable<Building> alliedKeeps,Building enemy,
            IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            var nearby=alliedKeeps.Where(b=>b.Owner!=home.Owner && Distance(home.X,home.Y,b.X,b.Y)<=64)
                .OrderBy(b=>Distance(home.X,home.Y,b.X,b.Y)).ThenBy(b=>b.Owner).ToList();
            // Bound the span across the whole cluster, not just each pair of neighbours.
            var keeps=new List<Building>{home};
            foreach(var keep in nearby)
                if(keeps.All(k=>Distance(k.X,k.Y,keep.X,keep.Y)<=96)) keeps.Add(keep);
            while(keeps.Count>=2) {
                var result=ForGroup(keeps.OrderBy(k=>k.Owner).ToList(),enemy,buildings,read);
                if(result!=null) return result;
                keeps.RemoveAt(keeps.Count-1);
            }
            return null;
        }

        private struct Bounds
        {
            internal int L,R,T,B;
            internal bool ClearSide(Survey survey,int side,int at)
            {
                if(side<2) {for(int y=T;y<=B;y++) if(!survey.Edge(at,y)) return false;}
                else {for(int x=L;x<=R;x++) if(!survey.Edge(x,at)) return false;}
                return true;
            }
            internal IEnumerable<int> Outline()
            {
                for(int x=L;x<=R;x++){yield return Key(x,T);yield return Key(x,B);}
                for(int y=T+1;y<B;y++){yield return Key(L,y);yield return Key(R,y);}
            }
        }

        private static TeamEnclosure ForGroup(List<Building> keeps,Building enemy,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            var s=new Survey(read,buildings,keeps);
            var min=new Bounds{L=keeps.Min(b=>b.X)-12,R=keeps.Max(b=>b.X)+12,T=keeps.Min(b=>b.Y)-12,B=keeps.Max(b=>b.Y)+12};
            // A future courtyard needs a little room around the keep even with no prebuilt castle.
            var box=min;
            for(;;) {
                if(box.L<5 || box.T<5 || box.R>=Width-5 || box.B>=Width-5 ||
                    min.L-box.L>36 || box.R-min.R>36 || min.T-box.T>36 || box.B-min.B>36) return null;
                bool west=box.ClearSide(s,0,box.L),east=box.ClearSide(s,1,box.R);
                bool north=box.ClearSide(s,2,box.T),south=box.ClearSide(s,3,box.B);
                if(west&&east&&north&&south) break;
                if(!west)box.L--; if(!east)box.R++; if(!north)box.T--; if(!south)box.B++;
            }
            // Move a clear side onto a nearby bank or stretch of an allied curtain.
            // Compare the entire outline, so extra stone at both ends counts too.
            for(int side=0;side<4;side++) {
                var best=box; int bestCost=Cost(box,s);
                for(int shift=1;shift<=18;shift++) {
                    var b=box;
                    switch(side){case 0:b.L-=shift;break;case 1:b.R+=shift;break;case 2:b.T-=shift;break;default:b.B+=shift;break;}
                    if(b.L<5||b.T<5||b.R>=Width-5||b.B>=Width-5) break;
                    int cost=Cost(b,s);
                    if(cost<bestCost) {best=b;bestCost=cost;}
                }
                box=best;
            }
            var plan=new TeamEnclosure(keeps);
            return plan.CompletePlan(box,s,enemy) ? plan : null;
        }
        private static int Cost(Bounds b,Survey s)
        {
            int cost=0;
            foreach(int p in b.Outline()) {
                int x=p/Width,y=p%Width;
                if(!s.Edge(x,y)) return int.MaxValue;
                if(!NaturalBarrier(s.Tile(x,y)) && !s.Friendly(s.Tile(x,y))) cost++;
            }
            return cost;
        }
        private bool CompletePlan(Bounds b,Survey s,Building enemy)
        {
            boundary=b;
            var line=b.Outline().ToArray();
            var gates=new List<KeyValuePair<int,int>>();
            foreach(int p in line) {
                int x=p/Width,y=p%Width;
                bool vertical=x==b.L||x==b.R;
                if((vertical?Math.Min(y-b.T,b.B-y):Math.Min(x-b.L,b.R-x))<6) continue;
                int nx=x==b.L?-1:x==b.R?1:0,ny=y==b.T?-1:y==b.B?1:0;
                int score=Distance(x,y,enemy.X,enemy.Y)*2+
                    Math.Abs(vertical?2*y-b.T-b.B:2*x-b.L-b.R);
                if(!s.Footprint(x,y,3)) continue;
                bool outside=true;
                for(int n=4;n<=8;n++) {
                    var t=s.Tile(x+n*nx,y+n*ny);
                    if(t.path_connection_layer<=0||t.structure_layer!=0||Wall(t)) outside=false;
                }
                if(outside) gates.Add(new KeyValuePair<int,int>(p,score));
            }
            int gate=-1;var disconnected=new HashSet<int>();
            foreach(var candidate in gates.OrderBy(g=>g.Value)) {
                int x=candidate.Key/Width,y=candidate.Key%Width;
                int inside=Key(x+(x==b.L?1:x==b.R?-1:0),y+(y==b.T?1:y==b.B?-1:0));
                if(disconnected.Contains(inside)) continue;
                if(Approaches(b,s,inside,disconnected)) {gate=candidate.Key;break;}
                reserved.Clear();
            }
            if(gate<0)return false;
            int gx=gate/Width,gy=gate%Width,dx=gx==b.L?1:gx==b.R?-1:0,dy=gy==b.T?1:gy==b.B?-1:0;
            Sites.Add(new Site{X=gx,Y=gy,Mapper=dx!=0?145:144});
            for(int i=-6;i<=6;i++) Reserve(gx+i*dx,gy+i*dy,3);
            var anchors=new List<int>();var walls=new List<Site>();
            foreach(int p in line) {
                int x=p/Width,y=p%Width;var t=s.Tile(x,y);
                if(NaturalBarrier(t)){NaturalTiles++;anchors.Add(p);continue;}
                if(s.Friendly(t)) ExistingWallTiles++;
                // Keep existing friendly structures in the work list so a breach can be repaired.
                if(p!=gate) walls.Add(new Site{X=x,Y=y,Mapper=25});
            }
            PlaceTowers(b,s,enemy,anchors);
            foreach(var keep in Keeps) {
                if(s.Forts.Values.Any(f=>f.Owner==keep.Owner && Tower(f.Type) && Distance(f.X,f.Y,keep.X,keep.Y)<=24))continue;
                // Leave the first ring of build space around the keep for food, storage and housing.
                var candidates=from ax in new[]{-9,0,9} from ay in new[]{-9,0,9}
                    let x=keep.X+ax let y=keep.Y+ay
                    where (ax!=0 || ay!=0) && x>b.L+3 && x<b.R-3 && y>b.T+3 && y<b.B-3 &&
                        !Reserved(x,y) && s.Footprint(x,y,2) && Sites.All(p=>Distance(x,y,p.X,p.Y)>7)
                    orderby Distance(x,y,enemy.X,enemy.Y),x,y select new Site{X=x,Y=y,Mapper=110,KeepPost=true};
                var post=candidates.FirstOrDefault();
                if(post!=null) Sites.Add(post);
            }
            foreach(var post in Sites.Where(p=>p.Mapper==110).ToArray())
                if(!AddTowerAccess(post,b,s)) Sites.Remove(post);
            Sites.AddRange(walls.Where(w=>!Sites.Any(p=>p.X==w.X && p.Y==w.Y)));
            foreach(var site in Sites) Reserve(site.X,site.Y,3);
            return true;
        }

        private bool Approaches(Bounds b,Survey s,int start,HashSet<int> disconnected)
        {
            var prev=new Dictionary<int,int>{{start,-1}};var q=new Queue<int>();q.Enqueue(start);
            var unreached=new HashSet<int>(Keeps.Select(k=>k.Owner));
            while(q.Count!=0) {
                int p=q.Dequeue(),x=p/Width,y=p%Width;
                if(x<=b.L||x>=b.R||y<=b.T||y>=b.B) continue;
                var t=s.Tile(x,y); if(t.path_connection_layer<=0) continue;
                Building fort; s.Forts.TryGetValue(t.structure_layer,out fort);
                foreach(var k in Keeps) {
                    if(!unreached.Contains(k.Owner))continue;
                    bool arrived=t.structure_layer==k.Id || fort!=null && Gate(fort.Type) && fort.Owner==k.Owner ||
                        t.structure_layer==0 && !Wall(t) && (Distance(x,y,k.X,k.Y)<=5 ||
                        s.Forts.Values.Any(g=>Gate(g.Type)&&g.Owner==k.Owner && Distance(x,y,g.X+3,g.Y+3)<=5));
                    if(!arrived) continue;
                    unreached.Remove(k.Owner);
                    for(int cell=p;cell!=-1;cell=prev[cell]) {
                        int rx=cell/Width,ry=cell%Width;
                        if(Keeps.All(h=>Distance(rx,ry,h.X,h.Y)>12)) Reserve(rx,ry,3);
                    }
                }
                if(unreached.Count==0) return true;
                if(Wall(t)) continue;
                foreach(int offset in Neighbours) {
                    int next=p+offset;
                    if(prev.ContainsKey(next))continue;
                    prev.Add(next,p);q.Enqueue(next);
                }
            }
            disconnected.UnionWith(prev.Keys);
            return false;
        }
        private void Reserve(int x,int y,int r)
        {for(int i=-r;i<=r;i++)for(int j=-r;j<=r;j++)reserved.Add(Key(x+i,y+j));}

        private bool AddTowerAccess(Site post,Bounds b,Survey survey)
        {
            foreach(int direction in Neighbours) {
                int dx=Math.Abs(direction)==Width?Math.Sign(direction):0,dy=dx==0?direction:0;
                bool clear=true;
                for(int i=2;i<=9 && clear;i++) {
                    int x=post.X+dx*i,y=post.Y+dy*i;
                    clear=x>b.L && x<b.R && y>b.T && y<b.B && !Reserved(x,y) && survey.Open(x,y) &&
                        Sites.All(p=>p==post || Distance(x,y,p.X,p.Y)>3);
                }
                if(!clear) continue;
                // A turret door opens onto an adjacent high wall. The stair tool
                // drags down from the next tile to the ground landing.
                Sites.Add(new Site{X=post.X+2*dx,Y=post.Y+2*dy,Mapper=25,TowerAccess=true,ForTower=post});
                Sites.Add(new Site{X=post.X+3*dx,Y=post.Y+3*dy,Mapper=27,
                    EndX=post.X+8*dx,EndY=post.Y+8*dy,ForTower=post});
                for(int i=2;i<=9;i++) Reserve(post.X+dx*i,post.Y+dy*i,2);
                return true;
            }
            return false;
        }

        // A native castle can keep expanding after the first survey. Join both ends
        // of the original curtain around an obstruction, leaving it inside the ring.
        public bool TryBypass(int x,int y,IList<Building> buildings,Func<int,int,E.LogicDebugInfo> read)
        {
            int dx=x==boundary.L?-1:x==boundary.R?1:0,dy=y==boundary.T?-1:y==boundary.B?1:0;
            var survey=new Survey(read,buildings,Keeps);
            var original=new HashSet<int>(Sites.Where(p=>p.Mapper==25 && !p.TowerAccess).Select(p=>Key(p.X,p.Y)));
            int cx=x-boundary.L<boundary.R-x?boundary.L:boundary.R,cy=y-boundary.T<boundary.B-y?boundary.T:boundary.B;
            if(Distance(x,y,cx,cy)<=12 && CornerBypass(x,y,cx,cy,survey,original))return true;
            if(Math.Abs(dx)+Math.Abs(dy)!=1)return false;
            int before=1,after=1;
            while(before<=16 && !survey.Edge(x-before*dy,y-before*dx))before++;
            while(after<=16 && !survey.Edge(x+after*dy,y+after*dx))after++;
            if(before>16 || after>16)return false;
            for(int extra=0;extra<=5;extra++) {
                int left=before+extra,right=after+extra;
                var replaced=new HashSet<int>();
                for(int i=1-left;i<right;i++)replaced.Add(Key(x+i*dy,y+i*dx));
                if(!replaced.IsSubsetOf(original))return false;
                for(int n=1;n<=18;n++) foreach(int sign in new[]{1,-1}) {
                    int depth=n*sign;
                    var bypass=new HashSet<int>();
                    for(int i=-left;i<=right;i++)bypass.Add(Key(x+i*dy+depth*dx,y+i*dx+depth*dy));
                    for(int j=0;j<n;j++)foreach(int end in new[]{-left,right})
                        bypass.Add(Key(x+end*dy+j*dx*sign,y+end*dx+j*dy*sign));
                    if(sign<0 && bypass.Any(p=>Keeps.Any(k=>Distance(p/Width,p%Width,k.X,k.Y)<=9)))continue;
                    if(bypass.Any(p=>!GameWorld.ContainsCoordinate(p/Width,p%Width) || !survey.Edge(p/Width,p%Width))) continue;
                    // Do not draw across the outer approach of our gate or into an existing bypass.
                    if(bypass.Any(p=>Distance(Sites[0].X,Sites[0].Y,p/Width,p%Width)<6) ||
                        bypass.Any(p=>original.Contains(p) && p!=Key(x-left*dy,y-left*dx) && p!=Key(x+right*dy,y+right*dx)))continue;
                    ReplaceWalls(replaced,bypass,original,survey);
                    return true;
                }
            }
            return false;
        }
        private void ReplaceWalls(HashSet<int> replaced,HashSet<int> bypass,HashSet<int> original,Survey survey)
        {
            Sites.RemoveAll(p=>p.Mapper==25 && replaced.Contains(Key(p.X,p.Y)));
            foreach(int p in bypass.OrderBy(cell=>cell)) {
                int x=p/Width,y=p%Width;
                if(original.Contains(p) || NaturalBarrier(survey.Tile(x,y))) continue;
                var landing=Sites.FirstOrDefault(s=>s.Mapper==25 && s.X==x && s.Y==y);
                if(landing==null) Sites.Add(new Site{X=x,Y=y,Mapper=25});
                else landing.TowerAccess=false;
                Reserve(x,y,3);
            }
        }
        private bool CornerBypass(int x,int y,int cx,int cy,Survey s,HashSet<int> original)
        {
            int ix=cx==boundary.L?1:-1,iy=cy==boundary.T?1:-1;
            int a=Math.Abs(x-cx)+1,b=Math.Abs(y-cy)+1;
            while(a<=18 && !s.Edge(cx+a*ix,cy))a++;
            while(b<=18 && !s.Edge(cx,cy+b*iy))b++;
            if(a>18 || b>18)return false;
            var replaced=new HashSet<int>();
            for(int i=0;i<a;i++) replaced.Add(Key(cx+i*ix,cy));
            for(int i=0;i<b;i++) replaced.Add(Key(cx,cy+i*iy));
            if(!replaced.IsSubsetOf(original))return false;
            int start=Key(cx+a*ix,cy),end=Key(cx,cy+b*iy);
            for(int d=1;d<=16;d++) {
                var path=new HashSet<int>();
                for(int i=-d;i<=a;i++)path.Add(Key(cx+i*ix,cy-d*iy));
                for(int i=-d;i<=b;i++)path.Add(Key(cx-d*ix,cy+i*iy));
                for(int i=-d;i<=0;i++) {path.Add(Key(cx+a*ix,cy+i*iy)); path.Add(Key(cx+i*ix,cy+b*iy));}
                if(path.Any(p=> !s.Edge(p/Width,p%Width) || (p!=start && p!=end && original.Contains(p)) ||
                    Distance(p/Width,p%Width,Sites[0].X,Sites[0].Y)<6))continue;
                ReplaceWalls(replaced,path,original,s);return true;
            }
            return false;
        }

        private void PlaceTowers(Bounds b,Survey s,Building enemy,List<int> anchors)
        {
            var options=new List<Tuple<int,int,int>>();
            foreach(int p in b.Outline()) {
                int x=p/Width,y=p%Width,dx=x==b.L?1:x==b.R?-1:0,dy=y==b.T?1:y==b.B?-1:0;
                if(dx!=0 && dy!=0) continue;
                // The tower stands behind the wall, clear of the gate's walk lane.
                int tx=x+dx*4,ty=y+dy*4;
                if(Distance(x,y,Sites[0].X,Sites[0].Y)<8 || Reserved(tx,ty) || !s.Footprint(tx,ty,2)) continue;
                if(Reserved(tx+2,ty+2)||Reserved(tx-2,ty-2))continue;
                int natural=anchors.Count==0?30:anchors.Min(a=>Distance(x,y,a/Width,a%Width));
                if(NaturalBarrier(s.Tile(x,y)))continue;
                // Sample the approaches on the enemy side of this wall. A ford
                // channels troops onto a bank even when the curtain is set inland.
                int crossing=20;
                for(int d=0;d<=16;d+=2) for(int across=-8;across<=8;across+=2) {
                    var ground=s.Tile(x-d*dx+across*dy,y-d*dy+across*dx);
                    if((ground.logic_layer&Ford)!=0 && ground.path_connection_layer>0)
                        crossing=Math.Min(crossing,d+Math.Abs(across));
                }
                int score=Math.Min(30,natural)*4+crossing*4+Distance(x,y,enemy.X,enemy.Y)/6;
                options.Add(Tuple.Create(score,tx,ty));
            }
            foreach(var post in options.OrderBy(t=>t.Item1).ThenBy(t=>t.Item2).ThenBy(t=>t.Item3)) {
                if(Sites.Any(g=>Distance(post.Item2,post.Item3,g.X,g.Y)<16))continue;
                Sites.Add(new Site{X=post.Item2,Y=post.Item3,Mapper=110});
                if(Sites.Count==3)break;
            }
        }
    }
}
